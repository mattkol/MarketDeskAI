using System.Collections.ObjectModel;
using System.Globalization;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class PortfolioPageViewModel : PageViewModel
{
    private readonly ILocalWorkspaceStore _store;
    private readonly IMarketDataService _marketData;
    private readonly SettingsPageViewModel _settings;
    private readonly TaskRunner _runner;
    private readonly IAlertEvaluator? _alertEvaluator;
    private readonly Dictionary<Guid, (string Symbol, string? Exchange, string Currency, PortfolioQuote Quote)> _quotes = [];
    private IReadOnlyList<Holding> _holdings = [];
    private PortfolioRow? _selectedRow;
    private string _symbol = "", _exchange = "", _quantity = "", _cost = "", _currency = "USD";
    private string _status = "Holdings are local. Select a holding and load its close explicitly to calculate market value.";
    private bool _busy, _loaded;
    private CancellationTokenSource? _activePriceRequest;

    public PortfolioPageViewModel(ILocalWorkspaceStore store, IMarketDataService marketData, SettingsPageViewModel settings, TaskRunner runner,
        IAlertEvaluator? alertEvaluator = null)
        : base(PageCatalog.All.Single(page => page.Id == "portfolio"))
    {
        _store = store;
        _marketData = marketData;
        _settings = settings;
        _runner = runner;
        _alertEvaluator = alertEvaluator;
        _settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SettingsPageViewModel.UseSampleData)) return;
            _quotes.Clear();
            RebuildRows();
            Status = "Data mode changed; load closing prices explicitly for the new mode.";
        };
        LoadCommand = new AsyncRelayCommand(LoadAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync);
        LoadPriceCommand = new AsyncRelayCommand(LoadPriceAsync);
        NewCommand = new RelayCommand(_ => ClearForm());
        CancelPriceCommand = new RelayCommand(_ => _activePriceRequest?.Cancel());
    }

    public ObservableCollection<PortfolioRow> Rows { get; } = [];
    public ObservableCollection<PortfolioCurrencySummary> Summaries { get; } = [];
    public PortfolioRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value) || value is null) return;
            var holding = value.Holding;
            Symbol = holding.Symbol;
            Exchange = holding.Exchange ?? "";
            Quantity = holding.Quantity.ToString(CultureInfo.CurrentCulture);
            CostPerUnit = holding.CostPerUnit.ToString(CultureInfo.CurrentCulture);
            Currency = holding.Currency;
        }
    }
    public string Symbol { get => _symbol; set => SetProperty(ref _symbol, value); }
    public string Exchange { get => _exchange; set => SetProperty(ref _exchange, value); }
    public string Quantity { get => _quantity; set => SetProperty(ref _quantity, value); }
    public string CostPerUnit { get => _cost; set => SetProperty(ref _cost, value); }
    public string Currency { get => _currency; set => SetProperty(ref _currency, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public bool IsLoadingPrice => _activePriceRequest is not null;
    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand RemoveCommand { get; }
    public AsyncRelayCommand LoadPriceCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand CancelPriceCommand { get; }
    public Task InitializeAsync() => _loaded ? Task.CompletedTask : LoadAsync();

    #region TaskRunner work and UI continuations

    private Task<LocalWorkspace> ReadWorkAsync(CancellationToken token) => _store.ReadAsync(token);
    private Task<LocalWorkspace> UpdateWorkAsync(Func<LocalWorkspace, LocalWorkspace> update, CancellationToken token) =>
        _store.UpdateAsync(update, token);
    private async Task<EvaluatedHistory> ReadPriceWorkAsync(bool sample, Holding holding, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var result = await _marketData.GetHistoryAsync(sample, holding.Symbol, holding.Exchange, today.AddDays(-10), today, 0, false, token);
        return await EodAlertEvaluation.EvaluateAsync(_alertEvaluator, sample, holding.Symbol, holding.Exchange, result, token);
    }
    private void ApplyWorkspaceOnUi(LocalWorkspace state, Guid? selectedId, string status)
    {
        _holdings = state.Holdings;
        RebuildRows(selectedId);
        _loaded = true;
        Status = status;
    }
    private void ApplyPriceOnUi(EvaluatedHistory history, Holding holding, bool sample)
    {
        var snapshot = history.Snapshot;
        if (_settings.UseSampleData != sample)
        {
            Status = "Data mode changed while loading; the previous result was not applied.";
            return;
        }
        var bar = snapshot.Data.Items.Where(item => item.Close > 0 &&
                string.Equals(item.Symbol, holding.Symbol, StringComparison.OrdinalIgnoreCase) &&
                (holding.Exchange is null || string.Equals(item.Exchange, holding.Exchange, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(item => item.Date).FirstOrDefault();
        if (bar is null || string.IsNullOrWhiteSpace(bar.Currency) ||
            !string.Equals(bar.Currency, holding.Currency, StringComparison.OrdinalIgnoreCase))
        {
            _quotes.Remove(holding.Id);
            RebuildRows(holding.Id);
            Status = "No usable close in the holding's currency was returned; market value is unavailable." +
                (history.AlertEvaluationFailed ? " Local alert evaluation also failed." : "");
            return;
        }
        _quotes[holding.Id] = (holding.Symbol, holding.Exchange, holding.Currency,
            new PortfolioQuote(bar.Close!.Value, bar.Currency, bar.Date, snapshot.Source, snapshot.RetrievedAt, snapshot.IsStale));
        RebuildRows(holding.Id);
        Status = "Closing price loaded. No currency conversion is performed." +
            (history.AlertEvaluationFailed ? " Local alert evaluation failed; check local workspace storage." : "");
    }

    private void RebuildRows(Guid? selectedId = null)
    {
        selectedId ??= SelectedRow?.Holding.Id;
        Rows.Clear();
        foreach (var holding in _holdings)
        {
            PortfolioQuote? quote = null;
            if (_quotes.TryGetValue(holding.Id, out var saved) && saved.Symbol == holding.Symbol &&
                saved.Exchange == holding.Exchange && saved.Currency == holding.Currency)
                quote = saved.Quote;
            Rows.Add(PortfolioValuation.Row(holding, quote));
        }
        Summaries.Clear();
        foreach (var summary in PortfolioValuation.Summarize(Rows)) Summaries.Add(summary);
        SelectedRow = Rows.FirstOrDefault(row => row.Holding.Id == selectedId);
    }

    #endregion

    #region TaskRunner calls

    private Task LoadAsync() => RunWorkspaceAsync(ReadWorkAsync, SelectedRow?.Holding.Id, "Local holdings loaded.");

    private Task SaveAsync()
    {
        var symbol = Symbol.Trim().ToUpperInvariant();
        var exchange = Exchange.Trim().ToUpperInvariant();
        var currency = Currency.Trim().ToUpperInvariant();
        if (symbol.Length is 0 or > 30 || exchange.Length > 30 || currency.Length != 3 ||
            currency.Any(character => character is < 'A' or > 'Z') ||
            !decimal.TryParse(Quantity, NumberStyles.Number, CultureInfo.CurrentCulture, out var quantity) || quantity <= 0 ||
            !decimal.TryParse(CostPerUnit, NumberStyles.Number, CultureInfo.CurrentCulture, out var cost) || cost < 0 ||
            quantity > 1_000_000_000 || cost > 1_000_000_000)
            return Invalid("Enter a symbol, a three-letter currency, positive quantity and nonnegative cost per unit.");
        var old = SelectedRow?.Holding;
        var holding = new Holding(old?.Id ?? Guid.NewGuid(), symbol, exchange.Length == 0 ? null : exchange, quantity, cost, currency);
        return RunWorkspaceAsync(token => UpdateWorkAsync(state => state with
        {
            Holdings = [.. state.Holdings.Where(item => item.Id != holding.Id), holding]
        }, token), holding.Id, "Holding saved locally.");
    }

    private Task RemoveAsync()
    {
        var holding = SelectedRow?.Holding;
        if (holding is null) return Invalid("Select a holding to remove.");
        return RunWorkspaceAsync(token => UpdateWorkAsync(state => state with
        {
            Holdings = state.Holdings.Where(item => item.Id != holding.Id).ToArray()
        }, token), null, "Holding removed.");
    }

    private async Task LoadPriceAsync()
    {
        var holding = SelectedRow?.Holding;
        if (holding is null) { await Invalid("Select a holding first."); return; }
        if (IsBusy) return;
        var sample = _settings.UseSampleData;
        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        _activePriceRequest = cancellation;
        OnPropertyChanged(nameof(IsLoadingPrice));
        try
        {
            await _runner.ExecuteAsync(token => ReadPriceWorkAsync(sample, holding, token),
                result => ApplyPriceOnUi(result, holding, sample), cancellation.Token);
        }
        catch (OperationCanceledException) { Status = "Price load cancelled. A request already sent may count against the provider quota."; }
        catch (Exception ex) when (ex is MarketDataException or ArgumentException)
        {
            Status = $"Price could not be loaded: {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Status = "Price could not be loaded because local storage is unavailable or invalid.";
        }
        finally
        {
            _activePriceRequest = null;
            OnPropertyChanged(nameof(IsLoadingPrice));
            IsBusy = false;
        }
    }

    private async Task RunWorkspaceAsync(Func<CancellationToken, Task<LocalWorkspace>> work, Guid? selectedId, string status)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await _runner.ExecuteAsync(work, result => ApplyWorkspaceOnUi(result, selectedId, status)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Status = "Local holdings could not be accessed or are invalid.";
        }
        finally { IsBusy = false; }
    }

    private void ClearForm()
    {
        SelectedRow = null;
        Symbol = Exchange = Quantity = CostPerUnit = "";
        Currency = "USD";
    }
    private Task Invalid(string message) { Status = message; return Task.CompletedTask; }

    #endregion
}
