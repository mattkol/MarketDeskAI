using System.Collections.ObjectModel;
using System.Globalization;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed record ReferenceItem(string Code, string Name, string Details);
public sealed record ReferenceData(IReadOnlyList<ReferenceItem> Exchanges, IReadOnlyList<ReferenceItem> Currencies,
    IReadOnlyList<ReferenceItem> Timezones, string ExchangeStatus);

public sealed class ReferencePageViewModel : PageViewModel
{
    private readonly IMarketDataService _marketData;
    private readonly SettingsPageViewModel _settings;
    private readonly TaskRunner _runner;
    private readonly IReferenceDataService? _references;
    private readonly IRequestBudget? _budget;
    private ReferenceData? _data;
    private MarketSnapshot<MarketPage<MarketReference>>? _providerPage;
    private readonly List<int> _previousProviderOffsets = [];
    private CancellationTokenSource? _activeRequest;
    private int _generation;
    private string _category = "Exchanges", _query = "", _status = "Reference data has not been loaded.";
    private string _budgetStatus = "Local usage has not been checked.";
    private ReferenceItem? _selected;
    private bool _busy;
    private int _page, _pageCount;

    public ReferencePageViewModel(IMarketDataService marketData, SettingsPageViewModel settings, TaskRunner runner,
        IReferenceDataService? references = null, IRequestBudget? budget = null)
        : base(PageCatalog.All.Single(page => page.Id == "reference-data"))
    {
        _marketData = marketData;
        _settings = settings;
        _runner = runner;
        _references = references;
        _budget = budget;
        ReloadCommand = new AsyncRelayCommand(RefreshAsync);
        SearchCommand = new RelayCommand(_ => { _page = 0; ApplyFilter(); });
        PreviousCommand = new RelayCommand(_ => { if (_page > 0) { _page--; ApplyFilter(); } });
        NextCommand = new RelayCommand(_ => { if (_page + 1 < _pageCount) { _page++; ApplyFilter(); } });
        CachedProviderCommand = new AsyncRelayCommand(() => LoadProviderAsync(cachedOnly: true, next: false, refresh: false));
        LoadProviderCommand = new AsyncRelayCommand(() => LoadProviderAsync(cachedOnly: false, next: false, refresh: false));
        RefreshProviderCommand = new AsyncRelayCommand(() => LoadProviderAsync(cachedOnly: false, next: false, refresh: true));
        NextProviderCommand = new AsyncRelayCommand(() => LoadProviderAsync(cachedOnly: false, next: true, refresh: false));
        PreviousProviderCommand = new AsyncRelayCommand(() => LoadProviderAsync(cachedOnly: true, next: false, refresh: false, previous: true));
        CheckUsageCommand = new AsyncRelayCommand(CheckUsageAsync);
        CancelCommand = new RelayCommand(_ => _activeRequest?.Cancel());
        _settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SettingsPageViewModel.UseSampleData)) return;
            _generation++;
            _providerPage = null;
            _previousProviderOffsets.Clear();
            _data = null;
            _page = 0;
            ApplyFilter();
            Status = "Data mode changed; reload local reference data.";
        };
    }

    public string[] Categories { get; } = ["Exchanges", "Currencies", "Timezones"];
    public string Category
    {
        get => _category;
        set { if (SetProperty(ref _category, value)) { _generation++; _providerPage = null; _previousProviderOffsets.Clear(); _page = 0; ApplyFilter(); } }
    }
    public string Query { get => _query; set => SetProperty(ref _query, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string BudgetStatus { get => _budgetStatus; private set => SetProperty(ref _budgetStatus, value); }
    public string PageStatus => _pageCount == 0 ? "No results" : $"Page {_page + 1} of {_pageCount}";
    public ReferenceItem? SelectedItem { get => _selected; set => SetProperty(ref _selected, value); }
    public ObservableCollection<ReferenceItem> Results { get; } = [];
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public bool IsRequestActive => _activeRequest is not null;
    public AsyncRelayCommand ReloadCommand { get; }
    public RelayCommand SearchCommand { get; }
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public AsyncRelayCommand CachedProviderCommand { get; }
    public AsyncRelayCommand LoadProviderCommand { get; }
    public AsyncRelayCommand RefreshProviderCommand { get; }
    public AsyncRelayCommand NextProviderCommand { get; }
    public AsyncRelayCommand PreviousProviderCommand { get; }
    public AsyncRelayCommand CheckUsageCommand { get; }
    public RelayCommand CancelCommand { get; }

    #region TaskRunner work and UI continuations
    private async Task<ReferenceData> ReadWorkAsync(bool sample, CancellationToken token)
    {
        var catalog = await _marketData.GetCachedCatalogAsync(sample, token);
        token.ThrowIfCancellationRequested();
        var exchanges = catalog?.Data.Items.Where(item => !string.IsNullOrWhiteSpace(item.Exchange))
            .GroupBy(item => item.Exchange!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ReferenceItem(group.Key, "Exchange code from cached listings",
                $"Listings in cached first page: {string.Join(", ", group.Select(item => item.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).Take(20))}"))
            .OrderBy(item => item.Code).ToArray() ?? [];
        var currencyRegions = CultureInfo.GetCultures(CultureTypes.SpecificCultures).Select(culture => new RegionInfo(culture.Name))
            .GroupBy(region => region.ISOCurrencySymbol, StringComparer.OrdinalIgnoreCase);
        var currencies = currencyRegions.Select(group => new ReferenceItem(group.Key, group.First().CurrencyEnglishName,
            $"Regions: {string.Join(", ", group.Select(region => region.EnglishName).Distinct().Order())}"))
            .OrderBy(item => item.Code).ToArray();
        var timezones = TimeZoneInfo.GetSystemTimeZones()
            .Select(zone => new ReferenceItem(zone.Id, zone.DisplayName, $"Standard name: {zone.StandardName}; base UTC offset: {zone.BaseUtcOffset}"))
            .ToArray();
        var exchangeStatus = catalog is null
            ? "No cached catalog for this mode. Browse symbols in Ticker Search first."
            : $"Exchange codes from the cached first catalog page only ({catalog.Source}, retrieved {catalog.RetrievedAt:g}" +
              (catalog.IsStale ? ", stale)." : ").") + " This is not a complete exchange directory.";
        return new ReferenceData(exchanges, currencies, timezones, exchangeStatus);
    }
    private void ApplyOnUi(ReferenceData data, bool sample)
    {
        if (sample != _settings.UseSampleData)
        {
            Status = "Data mode changed while loading; reload local reference data.";
            return;
        }
        _data = data;
        _providerPage = null;
        _previousProviderOffsets.Clear();
        _page = 0;
        ApplyFilter();
    }
    private void ApplyFilter()
    {
        IEnumerable<ReferenceItem>? source = _providerPage is not null
            ? _providerPage.Data.Items.Select(item => new ReferenceItem(item.Code, item.Name, item.Details))
            : Category switch
            {
                "Exchanges" => _data?.Exchanges,
                "Currencies" => _data?.Currencies,
                "Timezones" => _data?.Timezones,
                _ => null
            };
        var query = Query.Trim();
        var matches = (source ?? []).Where(item => item.Code.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Details.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _pageCount = (matches.Length + 49) / 50;
        _page = Math.Clamp(_page, 0, Math.Max(0, _pageCount - 1));
        Results.Clear();
        foreach (var item in matches.Skip(_page * 50).Take(50)) Results.Add(item);
        SelectedItem = null;
        OnPropertyChanged(nameof(PageStatus));
        Status = _providerPage is { } provider
            ? $"Marketstack {Category.ToLowerInvariant()}: records {provider.Data.Offset + (provider.Data.Count == 0 ? 0 : 1)}–{provider.Data.Offset + provider.Data.Count} of {provider.Data.Total}; " +
              $"retrieved {provider.RetrievedAt:g}" + (provider.IsStale ? " (stale). " : ". ") +
              (provider.Data.HasNext ? "More provider pages are available. " : "") +
              "Search applies only to this loaded page. Exchange listing does not guarantee EOD coverage."
            : _data is null ? "Reference data has not been loaded."
            : Category switch
            {
                "Exchanges" => _data.ExchangeStatus,
                "Currencies" => "Currency codes and regions come from this device's installed .NET/OS culture data, not Marketstack.",
                "Timezones" => "Timezones come from this device's operating system, not Marketstack.",
                _ => "Reference data has not been loaded."
            };
    }
    private async Task<MarketSnapshot<MarketPage<MarketReference>>?> ReadProviderWorkAsync(
        ReferenceCategory category, int offset, bool cachedOnly, bool refresh, CancellationToken token) =>
        cachedOnly ? await _references!.GetCachedReferenceAsync(category, offset, token)
                   : await _references!.GetReferenceAsync(category, offset, refresh, token);

    private void ApplyProviderOnUi(MarketSnapshot<MarketPage<MarketReference>>? snapshot, int generation, bool next, bool previous)
    {
        if (generation != _generation || _settings.UseSampleData)
        {
            Status = "Category or data mode changed while loading; the result was not applied.";
            return;
        }
        if (snapshot is null)
        {
            Status = "No cached Marketstack reference page for this category. Load it explicitly to request it.";
            return;
        }
        if (next && _providerPage is not null) _previousProviderOffsets.Add(_providerPage.Data.Offset);
        else if (previous) _previousProviderOffsets.RemoveAt(_previousProviderOffsets.Count - 1);
        else _previousProviderOffsets.Clear();
        _providerPage = snapshot;
        _page = 0;
        ApplyFilter();
    }

    private Task<int> ReadBudgetWorkAsync(CancellationToken token) => _budget!.GetUsedAsync(token);
    private void ApplyBudgetOnUi(int used) => BudgetStatus = $"Local estimate: {used} of {_budget!.Limit} requests used this UTC month. Provider usage may differ.";
    #endregion

    #region TaskRunner calls
    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        var sample = _settings.UseSampleData;
        IsBusy = true;
        try { await _runner.ExecuteAsync(token => ReadWorkAsync(sample, token), result => ApplyOnUi(result, sample)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CultureNotFoundException or TimeZoneNotFoundException)
        {
            Status = "Local reference data could not be loaded.";
        }
        finally { IsBusy = false; }
    }

    private async Task CheckUsageAsync()
    {
        if (IsBusy) return;
        if (_budget is null) { BudgetStatus = "Local usage is unavailable."; return; }
        IsBusy = true;
        try { await _runner.ExecuteAsync(ReadBudgetWorkAsync, ApplyBudgetOnUi); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { BudgetStatus = "Local usage could not be read."; }
        finally { IsBusy = false; }
    }

    private async Task LoadProviderAsync(bool cachedOnly, bool next, bool refresh, bool previous = false)
    {
        if (IsBusy) return;
        if (_settings.UseSampleData) { Status = "Switch to Marketstack mode to explore its reference data; local sample data remains available."; return; }
        if (_references is null) { Status = "Marketstack reference data is unavailable."; return; }
        if (!Enum.TryParse<ReferenceCategory>(Category, out var category) || !Enum.IsDefined(category))
        { Status = "Select a reference category."; return; }
        if (next && (_providerPage is null || !_providerPage.Data.HasNext))
        { Status = "No additional provider page is available."; return; }
        if (previous && _previousProviderOffsets.Count == 0)
        { Status = "No previous provider page is available."; return; }
        var offset = next ? checked(_providerPage!.Data.Offset + _providerPage.Data.Count)
            : previous ? _previousProviderOffsets[^1] : 0;
        var generation = _generation;
        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        _activeRequest = cancellation;
        OnPropertyChanged(nameof(IsRequestActive));
        try
        {
            await _runner.ExecuteAsync(token => ReadProviderWorkAsync(category, offset, cachedOnly, refresh, token),
                result => ApplyProviderOnUi(result, generation, next, previous), cancellation.Token);
        }
        catch (OperationCanceledException) { Status = "Reference loading cancelled. A request already sent may count against the provider quota."; }
        catch (MarketDataException ex) { Status = ex.Message; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { Status = "Reference data could not be loaded from local storage or the provider."; }
        finally
        {
            if (!cachedOnly) BudgetStatus = "Local usage may have changed; check again.";
            _activeRequest = null;
            OnPropertyChanged(nameof(IsRequestActive));
            IsBusy = false;
        }
    }
    #endregion
}
