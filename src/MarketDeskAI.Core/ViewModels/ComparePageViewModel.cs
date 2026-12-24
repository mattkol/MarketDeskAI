using System.Collections.ObjectModel;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed record ComparisonPageOption(int Index, string Label);

public sealed class ComparePageViewModel : PageViewModel
{
    private sealed record ComparisonRun(bool Sample, DateOnly From, DateOnly To, int Generation,
        IReadOnlyList<ComparisonInput> Inputs, IReadOnlyList<ComparisonSeries> Results, bool AlertEvaluationFailed);
    private readonly IMarketDataService _marketData;
    private readonly SettingsPageViewModel _settings;
    private readonly TaskRunner _runner;
    private readonly ISaveCsvPicker _picker;
    private readonly IAlertEvaluator _alerts;
    private readonly IRequestBudget? _budget;
    private readonly TimeProvider _clock;
    private string _listings = "DEMO@SAMPLE, EXAMPLE@SAMPLE";
    private string _status = "Choose two or three listings and select Compare.";
    private string _coverageStatus = "No comparison loaded.";
    private string _currencyStatus = "";
    private string _budgetStatus = "Local usage has not been checked.";
    private DateTime _from, _to;
    private bool _busy;
    private bool _usageChecked;
    private CancellationTokenSource? _activeRequest;
    private IReadOnlyList<ComparisonSeries> _chartSeries = [];
    private ComparisonRun? _run;
    private ComparisonPageOption? _selectedPage;
    private DateOnly? _suggestedFrom;
    private int _generation;

    public ComparePageViewModel(IMarketDataService marketData, SettingsPageViewModel settings, TaskRunner runner,
        ISaveCsvPicker picker, IAlertEvaluator alerts, IRequestBudget? budget = null, TimeProvider? clock = null) : base(PageCatalog.All.Single(page => page.Id == "compare"))
    {
        _marketData = marketData;
        _settings = settings;
        _runner = runner;
        _picker = picker;
        _alerts = alerts;
        _budget = budget;
        _clock = clock ?? TimeProvider.System;
        _to = _clock.GetUtcNow().UtcDateTime.Date;
        var preferredStart = new DateTime(2026, 9, 25);
        _from = preferredStart < _to.AddYears(-1) ? _to.AddYears(-1) : preferredStart > _to ? _to : preferredStart;
        CompareCommand = new AsyncRelayCommand(CompareAsync);
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        CancelCommand = new RelayCommand(_ => _activeRequest?.Cancel());
        CheckUsageCommand = new AsyncRelayCommand(CheckUsageAsync);
        LoadNextPageCommand = new AsyncRelayCommand(LoadNextPageAsync);
        UseSuggestedStartCommand = new RelayCommand(_ => UseSuggestedStartOnUi());
        _settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SettingsPageViewModel.UseSampleData)) return;
            _usageChecked = false;
            InvalidateOnUi("Data mode changed; run a comparison for the selected mode.");
        };
    }

    public string Listings { get => _listings; set { if (SetProperty(ref _listings, value)) InvalidateOnUi("Listings changed; run a new comparison."); } }
    public DateTime From { get => _from; set { if (SetProperty(ref _from, value)) InvalidateOnUi("Dates changed; run a new comparison."); } }
    public DateTime To { get => _to; set { if (SetProperty(ref _to, value)) InvalidateOnUi("Dates changed; run a new comparison."); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string BudgetStatus { get => _budgetStatus; private set => SetProperty(ref _budgetStatus, value); }
    public string CoverageStatus { get => _coverageStatus; private set => SetProperty(ref _coverageStatus, value); }
    public string CurrencyStatus { get => _currencyStatus; private set => SetProperty(ref _currencyStatus, value); }
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public bool IsComparing => _activeRequest is not null;
    public bool HasSuggestedStart => _suggestedFrom.HasValue;
    public ObservableCollection<ComparisonSeries> Results { get; } = [];
    public ObservableCollection<ComparisonPageOption> MorePages { get; } = [];
    public ComparisonPageOption? SelectedPage { get => _selectedPage; set => SetProperty(ref _selectedPage, value); }
    public IReadOnlyList<ComparisonSeries> ChartSeries { get => _chartSeries; private set => SetProperty(ref _chartSeries, value); }
    public AsyncRelayCommand CompareCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand CheckUsageCommand { get; }
    public AsyncRelayCommand LoadNextPageCommand { get; }
    public RelayCommand UseSuggestedStartCommand { get; }

    #region TaskRunner work and UI continuations
    private async Task<ComparisonRun> CompareWorkAsync(
        (string Symbol, string? Exchange)[] listings, bool sample, DateOnly from, DateOnly to, int generation, CancellationToken token)
    {
        var inputs = new List<ComparisonInput>();
        var alertEvaluationFailed = false;
        foreach (var (symbol, exchange) in listings)
        {
            var snapshot = await _marketData.GetHistoryAsync(sample, symbol, exchange, from, to, 0, false, token);
            if (snapshot.Data.Offset != 0 || snapshot.Data.Count != snapshot.Data.Items.Count ||
                snapshot.Data.Count < 0 || snapshot.Data.Total < snapshot.Data.Count ||
                (snapshot.Data.Count == 0 && snapshot.Data.Total > 0))
                throw new InvalidDataException("History pagination is invalid.");
            var evaluated = await EodAlertEvaluation.EvaluateAsync(_alerts, sample, symbol, exchange, snapshot, token);
            alertEvaluationFailed |= evaluated.AlertEvaluationFailed;
            inputs.Add(new ComparisonInput(symbol, exchange, snapshot));
        }
        return new(sample, from, to, generation, inputs, ComparisonData.Align(inputs), alertEvaluationFailed);
    }
    private async Task<ComparisonRun> LoadNextPageWorkAsync(ComparisonRun run, int index, CancellationToken token)
    {
        var input = run.Inputs[index];
        var last = input.LastPage;
        var offset = checked(last.Data.Offset + last.Data.Count);
        var next = await _marketData.GetHistoryAsync(run.Sample, input.Symbol, input.Exchange, run.From, run.To, offset, false, token);
        if (next.Data.Offset != offset || next.Data.Total != last.Data.Total ||
            next.Data.Count != next.Data.Items.Count || next.Data.Count == 0 ||
            !string.Equals(next.Source, last.Source, StringComparison.Ordinal))
            throw new InvalidDataException("History pagination changed. Reload the comparison.");
        var inputs = run.Inputs.ToArray();
        inputs[index] = input with { AdditionalPages = [.. input.AdditionalPages, next] };
        var results = ComparisonData.Align(inputs);
        var evaluated = await EodAlertEvaluation.EvaluateAsync(_alerts, run.Sample, input.Symbol, input.Exchange, next, token);
        return run with { Inputs = inputs, Results = results,
            AlertEvaluationFailed = run.AlertEvaluationFailed || evaluated.AlertEvaluationFailed };
    }
    private void ApplyOnUi(ComparisonRun outcome)
    {
        if (outcome.Generation != _generation || outcome.Sample != _settings.UseSampleData)
        {
            Status = "Inputs or data mode changed while loading; the result was not applied.";
            return;
        }
        _run = outcome;
        var results = outcome.Results;
        Results.Clear();
        foreach (var item in results) Results.Add(item);
        ChartSeries = results;
        var selectedIndex = SelectedPage?.Index;
        MorePages.Clear();
        for (var index = 0; index < outcome.Inputs.Count; index++)
        {
            var input = outcome.Inputs[index];
            var page = input.LastPage.Data;
            if (page.HasNext)
                MorePages.Add(new ComparisonPageOption(index,
                    $"{input.Symbol}@{input.Exchange} — loaded {page.Offset + page.Count} of {page.Total}"));
        }
        SelectedPage = MorePages.FirstOrDefault(option => option.Index == selectedIndex) ?? MorePages.FirstOrDefault();
        CoverageStatus = MorePages.Count > 0
            ? "Partial range: additional pages are available. Each selected next page may use one Marketstack request."
            : "All pages reported by the provider are loaded. Pages retrieved at different times can change.";
        Status = results.Count == 0 ? "No dates with a valid close are shared by the loaded pages." :
            "Aligned on dates with a valid close for every listing; each starts at 100.";
        CurrencyStatus = results.Any(item => item.HasUnknownCurrency)
            ? "Some loaded prices lack currency; currency consistency cannot be verified and normalized changes may be misleading if currency changed."
            : "";
        if (outcome.AlertEvaluationFailed)
            Status += " Local alert evaluation failed; check local workspace storage.";
    }
    private Task WriteCsvWorkAsync(string path, string csv, CancellationToken token) => File.WriteAllTextAsync(path, csv, token);
    private void ExportedOnUi() => Status = "Comparison CSV saved.";
    private Task<int> ReadBudgetWorkAsync(CancellationToken token) => _budget!.GetUsedAsync(token);
    private void ApplyBudgetOnUi(int used)
    {
        _usageChecked = true;
        BudgetStatus = $"Local estimate: {used} of {_budget!.Limit} requests used this UTC month. Provider usage may differ.";
    }
    private void InvalidateOnUi(string message)
    {
        _generation++;
        SetSuggestedStartOnUi(null);
        _run = null;
        Results.Clear();
        ChartSeries = [];
        MorePages.Clear();
        SelectedPage = null;
        CoverageStatus = "No comparison loaded.";
        CurrencyStatus = "";
        Status = message;
    }
    private void SetSuggestedStartOnUi(DateOnly? date)
    {
        _suggestedFrom = date;
        OnPropertyChanged(nameof(HasSuggestedStart));
    }
    private void UseSuggestedStartOnUi()
    {
        if (IsBusy || _suggestedFrom is not { } date) return;
        From = date.ToDateTime(TimeOnly.MinValue);
        Status = "Start date updated. Check local usage in Marketstack mode, then select Compare. Uncached pages may use requests.";
    }
    #endregion

    #region TaskRunner calls
    private async Task CheckUsageAsync()
    {
        if (IsBusy) return;
        _usageChecked = false;
        if (_budget is null) { BudgetStatus = "Local usage is unavailable."; return; }
        IsBusy = true;
        try { await _runner.ExecuteAsync(ReadBudgetWorkAsync, ApplyBudgetOnUi); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            BudgetStatus = "Local usage could not be read.";
        }
        finally { IsBusy = false; }
    }

    private async Task CompareAsync()
    {
        if (IsBusy) return;
        var sample = _settings.UseSampleData;
        var inputs = Listings.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split('@', StringSplitOptions.TrimEntries)).ToArray();
        if (inputs.Length is < 2 or > 3 || inputs.Any(parts => parts.Length != 2 ||
            parts.Any(part => part.Length is 0 or > 30 || !part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))) ||
            inputs.Select(parts => $"{parts[0]}@{parts[1]}").Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Length)
        {
            Status = "Enter two or three distinct SYMBOL@EXCHANGE entries separated by commas.";
            return;
        }
        var listings = inputs.Select(parts => (parts[0].ToUpperInvariant(), (string?)parts[1].ToUpperInvariant())).ToArray();
        var from = DateOnly.FromDateTime(From);
        var to = DateOnly.FromDateTime(To);
        var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
        if (from > to || from < today.AddYears(-1) || to > today)
        {
            Status = "Choose a date range within the last year.";
            return;
        }
        if (!sample && !_usageChecked)
        {
            Status = "Check local usage before comparing Marketstack histories; cached pages may not use requests.";
            return;
        }
        _usageChecked = false;
        SetSuggestedStartOnUi(null);
        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        _activeRequest = cancellation;
        OnPropertyChanged(nameof(IsComparing));
        var generation = _generation;
        try { await _runner.ExecuteAsync(token => CompareWorkAsync(listings, sample, from, to, generation, token), ApplyOnUi, cancellation.Token); }
        catch (OperationCanceledException)
        {
            Status = "Comparison cancelled. Requests already sent may count against the provider quota.";
        }
        catch (ComparisonCurrencyException ex)
        {
            if (generation == _generation && sample == _settings.UseSampleData)
            {
                SetSuggestedStartOnUi(ex.SuggestedFrom);
                Status = ex.Message;
            }
            else Status = "Inputs or data mode changed while loading; the result was not applied.";
        }
        catch (Exception ex) when (ex is MarketDataException or InvalidDataException)
        {
            Status = $"Comparison failed: {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            Status = "Comparison failed. Verify the listings and date range, local storage, and data source.";
        }
        finally
        {
            if (!sample) BudgetStatus = "Local usage may have changed; check again.";
            _activeRequest = null;
            OnPropertyChanged(nameof(IsComparing));
            IsBusy = false;
        }
    }
    private async Task LoadNextPageAsync()
    {
        if (IsBusy) return;
        var run = _run;
        var option = SelectedPage;
        if (run is null || option is null || option.Index >= run.Inputs.Count || !run.Inputs[option.Index].LastPage.Data.HasNext)
        {
            Status = "No additional page is selected.";
            return;
        }
        IsBusy = true;
        _usageChecked = false;
        SetSuggestedStartOnUi(null);
        using var cancellation = new CancellationTokenSource();
        _activeRequest = cancellation;
        OnPropertyChanged(nameof(IsComparing));
        try { await _runner.ExecuteAsync(token => LoadNextPageWorkAsync(run, option.Index, token), ApplyOnUi, cancellation.Token); }
        catch (OperationCanceledException) { Status = "Page load cancelled. A request already sent may count against the provider quota."; }
        catch (ComparisonCurrencyException ex)
        {
            if (run.Generation == _generation && run.Sample == _settings.UseSampleData)
            {
                SetSuggestedStartOnUi(ex.SuggestedFrom);
                Status = ex.Message;
            }
            else Status = "Inputs or data mode changed while loading; the result was not applied.";
        }
        catch (InvalidDataException ex) { Status = ex.Message; }
        catch (MarketDataException ex) { Status = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            Status = "The next page could not be loaded. Previously loaded data remains visible.";
        }
        finally
        {
            if (!run.Sample) BudgetStatus = "Local usage may have changed; check again.";
            _activeRequest = null;
            OnPropertyChanged(nameof(IsComparing));
            IsBusy = false;
        }
    }
    private async Task ExportAsync()
    {
        if (IsBusy) return;
        if (ChartSeries.Count == 0) { Status = "Run a comparison before exporting."; return; }
        var path = _picker.PickPath();
        if (path is null) return;
        var csv = ComparisonData.ToCsv(ChartSeries);
        IsBusy = true;
        try { await _runner.ExecuteAsync(token => WriteCsvWorkAsync(path, csv, token), ExportedOnUi); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = "CSV could not be saved to the selected location.";
        }
        finally { IsBusy = false; }
    }
    #endregion
}
