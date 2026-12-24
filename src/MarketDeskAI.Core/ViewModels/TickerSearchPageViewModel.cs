using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class TickerSearchPageViewModel : PageViewModel
{
    private readonly IMarketDataService _marketData;
    private readonly SettingsPageViewModel _settings;
    private readonly IRequestBudget _budget;
    private readonly TaskRunner _taskRunner;
    private readonly IAlertEvaluator? _alertEvaluator;
    private readonly ILocalWorkspaceStore? _workspace;
    private readonly ISaveCsvPicker? _csvPicker;
    private string _query = "DEMO";
    private Ticker? _selectedTicker;
    private Ticker? _detail;
    private string _status = "Choose a ticker and use the buttons to load data. No automatic requests are made.";
    private string _searchStatus = "No search results loaded.";
    private string _detailStatus = "No ticker details loaded.";
    private string _historyStatus = "No history loaded.";
    private string _budgetStatus = "Local usage has not been read.";
    private string _searchContext = "";
    private string _searchQuery = "";
    private string? _selectedSearchSymbol;
    private string _historyContext = "";
    private int _searchOffset;
    private int _historyOffset;
    private bool _searchHasNext;
    private bool _historyHasNext;
    private DateTime _from = DateTime.UtcNow.Date.AddMonths(-3);
    private DateTime _to = DateTime.UtcNow.Date;
    private IReadOnlyList<EodBar> _history = Array.Empty<EodBar>();
    private MarketSnapshot<MarketPage<EodBar>>? _historySnapshot;
    private Watchlist? _selectedWatchlist;
    private string _watchlistStatus = "Load local watchlists to add a selected listing.";
    private bool _busy;
    private bool _requestInProgress;
    private int _activeOperations;
    private double? _progress;
    private bool _catalogActivated;
    private int _searchGeneration;
    private int _queryVersion;
    private int? _restoredQueryVersion;

    public TickerSearchPageViewModel(IMarketDataService marketData, SettingsPageViewModel settings, IRequestBudget budget, TaskRunner taskRunner,
        IAlertEvaluator? alertEvaluator = null, ILocalWorkspaceStore? workspace = null, ISaveCsvPicker? csvPicker = null)
        : base(PageCatalog.All.Single(page => page.Id == "ticker-search"))
    {
        _marketData = marketData;
        _settings = settings;
        _budget = budget;
        _taskRunner = taskRunner;
        _alertEvaluator = alertEvaluator;
        _workspace = workspace;
        _csvPicker = csvPicker;
        _settings.PropertyChanged += OnSettingsChanged;
        SearchCommand = new AsyncRelayCommand(() => SearchAsync(false, false));
        BrowseCommand = new AsyncRelayCommand(BrowseAsync);
        RefreshSearchCommand = new AsyncRelayCommand(() => SearchAsync(true, false));
        NextSearchCommand = new AsyncRelayCommand(() => SearchAsync(false, true));
        DetailCommand = new AsyncRelayCommand(() => LoadDetailAsync(false));
        RefreshDetailCommand = new AsyncRelayCommand(() => LoadDetailAsync(true));
        HistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(false, false));
        RefreshHistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(true, false));
        NextHistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(false, true));
        CheckUsageCommand = new AsyncRelayCommand(CheckUsageAsync);
        LoadWatchlistsCommand = new AsyncRelayCommand(LoadWatchlistsAsync);
        AddToWatchlistCommand = new AsyncRelayCommand(AddToWatchlistAsync);
        ExportHistoryCommand = new AsyncRelayCommand(ExportHistoryAsync);
    }

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value)) return;
            _queryVersion++;
            if (!string.Equals(value.Trim(), _selectedSearchSymbol, StringComparison.OrdinalIgnoreCase))
                _selectedSearchSymbol = null;
            if (SelectedTicker is not null &&
                !string.Equals(value.Trim(), SelectedTicker.Symbol, StringComparison.OrdinalIgnoreCase))
                SelectedTicker = null;
        }
    }
    public Ticker? SelectedTicker
    {
        get => _selectedTicker;
        set
        {
            if (SetProperty(ref _selectedTicker, value) && value is not null)
                _selectedSearchSymbol = value.Symbol;
        }
    }
    public Ticker? Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string SearchStatus { get => _searchStatus; private set => SetProperty(ref _searchStatus, value); }
    public string DetailStatus { get => _detailStatus; private set => SetProperty(ref _detailStatus, value); }
    public string HistoryStatus { get => _historyStatus; private set => SetProperty(ref _historyStatus, value); }
    public string ModeStatus => _settings.UseSampleData ? "Mode: synthetic offline sample data (DEMO and EXAMPLE only)" : "Mode: Marketstack (requests use your saved key)";
    public string BudgetStatus { get => _budgetStatus; private set => SetProperty(ref _budgetStatus, value); }
    public bool SearchHasNext { get => _searchHasNext; private set => SetProperty(ref _searchHasNext, value); }
    public bool HistoryHasNext { get => _historyHasNext; private set => SetProperty(ref _historyHasNext, value); }
    public DateTime From { get => _from; set => SetProperty(ref _from, value); }
    public DateTime To { get => _to; set => SetProperty(ref _to, value); }
    public IReadOnlyList<EodBar> History { get => _history; private set => SetProperty(ref _history, value); }
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }
    public bool IsProgressIndeterminate => !_progress.HasValue;
    public double ProgressValue => _progress.GetValueOrDefault();
    public ObservableCollection<Ticker> Results { get; } = [];
    public ObservableCollection<Watchlist> Watchlists { get; } = [];
    public Watchlist? SelectedWatchlist { get => _selectedWatchlist; set => SetProperty(ref _selectedWatchlist, value); }
    public string WatchlistStatus { get => _watchlistStatus; private set => SetProperty(ref _watchlistStatus, value); }
    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand BrowseCommand { get; }
    public AsyncRelayCommand RefreshSearchCommand { get; }
    public AsyncRelayCommand NextSearchCommand { get; }
    public AsyncRelayCommand DetailCommand { get; }
    public AsyncRelayCommand RefreshDetailCommand { get; }
    public AsyncRelayCommand HistoryCommand { get; }
    public AsyncRelayCommand RefreshHistoryCommand { get; }
    public AsyncRelayCommand NextHistoryCommand { get; }
    public AsyncRelayCommand CheckUsageCommand { get; }
    public AsyncRelayCommand LoadWatchlistsCommand { get; }
    public AsyncRelayCommand AddToWatchlistCommand { get; }
    public AsyncRelayCommand ExportHistoryCommand { get; }

    public Task InitializeCatalogAsync()
    {
        if (_catalogActivated) return Task.CompletedTask;
        _catalogActivated = true;
        if (Results.Count != 0 || _requestInProgress) return Task.CompletedTask;
        return RestoreCatalogAsync(++_searchGeneration, _settings.UseSampleData);
    }

    private async void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsPageViewModel.UseSampleData)) return;
        OnPropertyChanged(nameof(ModeStatus));
        var generation = ++_searchGeneration;
        var input = Query;
        SelectedTicker = null;
        Results.Clear();
        Query = input;
        _selectedSearchSymbol = null;
        _restoredQueryVersion = null;
        _searchContext = "";
        SearchHasNext = false;
        SearchStatus = "No cached catalog loaded for this mode. Select Browse symbols to load one.";
        if (_catalogActivated) await RestoreCatalogAsync(generation, _settings.UseSampleData);
    }

    #region TaskRunner work and UI continuations

    private Task<MarketSnapshot<MarketPage<Ticker>>?> ReadCachedCatalogWorkAsync(bool sample, CancellationToken token) =>
        _marketData.GetCachedCatalogAsync(sample, token);

    private Task<MarketSnapshot<MarketPage<Ticker>>> SearchTickersWorkAsync(bool sample, string query, int offset, bool refresh, CancellationToken token) =>
        _marketData.SearchAsync(sample, query, offset, refresh, token);

    private Task<MarketSnapshot<Ticker>> ReadTickerWorkAsync(bool sample, string symbol, bool refresh, CancellationToken token) =>
        _marketData.GetTickerAsync(sample, symbol, refresh, token);

    private async Task<EvaluatedHistory> ReadHistoryWorkAsync(
        bool sample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
    {
        var result = await _marketData.GetHistoryAsync(sample, symbol, exchange, from, to, offset, refresh, token);
        return await EodAlertEvaluation.EvaluateAsync(_alertEvaluator, sample, symbol, exchange, result, token);
    }

    private Task<int> ReadBudgetWorkAsync(CancellationToken token) => _budget.GetUsedAsync(token);
    private Task<LocalWorkspace> ReadWatchlistsWorkAsync(CancellationToken token) => _workspace!.ReadAsync(token);
    private Task<LocalWorkspace> AddWatchlistEntryWorkAsync(Guid id, WatchlistEntry entry, CancellationToken token) =>
        _workspace!.UpdateAsync(state =>
        {
            var list = state.Watchlists.FirstOrDefault(item => item.Id == id)
                ?? throw new LocalWorkspaceConflictException("The selected watchlist no longer exists. Reload local watchlists.");
            if (list.Entries.Any(item => string.Equals(item.Symbol, entry.Symbol, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Exchange ?? "", entry.Exchange ?? "", StringComparison.OrdinalIgnoreCase)))
                throw new LocalWorkspaceConflictException("That listing is already in the selected watchlist.");
            return state with
            {
                Watchlists = state.Watchlists.Select(item => item.Id == id
                    ? item with { Entries = [.. item.Entries, entry] } : item).ToArray()
            };
        }, token);
    private Task WriteHistoryCsvWorkAsync(string path, string csv, CancellationToken token) => File.WriteAllTextAsync(path, csv, token);

    private void ApplyWatchlistsOnUi(LocalWorkspace workspace, Guid? selectedId, string status)
    {
        Watchlists.Clear();
        foreach (var list in workspace.Watchlists) Watchlists.Add(list);
        SelectedWatchlist = Watchlists.FirstOrDefault(list => list.Id == selectedId) ?? Watchlists.FirstOrDefault();
        WatchlistStatus = status;
    }
    private void HistoryExportedOnUi() => Status = "Visible history page exported to CSV.";

    private void ApplyCachedCatalogOnUi(MarketSnapshot<MarketPage<Ticker>>? result, int generation, bool sample, int originalQueryVersion)
    {
        if (generation != _searchGeneration || sample != _settings.UseSampleData) return;
        if (result is null)
        {
            SearchStatus = "No cached catalog for this mode. Select Browse symbols to load one.";
            return;
        }

        var input = Query;
        var queryUnchanged = originalQueryVersion == _queryVersion;
        SelectedTicker = null;
        Results.Clear();
        foreach (var ticker in result.Data.Items) Results.Add(ticker);
        Query = input;
        _selectedSearchSymbol = null;
        _searchOffset = result.Data.Offset + result.Data.Count;
        _searchContext = $"{sample}|";
        _searchQuery = "";
        _restoredQueryVersion = queryUnchanged ? _queryVersion : null;
        SearchHasNext = result.Data.HasNext;
        SearchStatus = Describe(result.Source, result.RetrievedAt, result.IsStale,
            $"Cached symbol catalog: {result.Data.Count} of {result.Data.Total} results.");
    }

    private void ApplyCachedCatalogErrorOnUi(int generation, bool sample)
    {
        if (generation == _searchGeneration && sample == _settings.UseSampleData)
            SearchStatus = "Cached symbol catalog could not be read from local storage.";
    }

    private void ApplySearchResultsOnUi(MarketSnapshot<MarketPage<Ticker>> result, int generation, bool sample, string query, string context)
    {
        if (generation != _searchGeneration)
        {
            Status = "Search results were not applied because the data mode changed.";
            return;
        }
        var input = Query;
        var selectedSearchSymbol = _selectedSearchSymbol;
        // Removing the selected item clears the editable picker's text through WPF binding.
        Results.Clear();
        foreach (var ticker in result.Data.Items) Results.Add(ticker);
        Query = input;
        _selectedSearchSymbol = selectedSearchSymbol;
        _searchOffset = result.Data.Offset + result.Data.Count;
        _searchContext = context;
        _searchQuery = query;
        _restoredQueryVersion = null;
        SearchHasNext = result.Data.HasNext;
        var searchDescription = query.Length == 0 ? "Browse symbols" : $"Search: {query}";
        SearchStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"{searchDescription}; {result.Data.Count} of {result.Data.Total} results.");
        if (result.Data.Total == 0)
        {
            SearchStatus += sample
                ? " Sample mode only contains DEMO and EXAMPLE. To search real tickers, turn off 'Use offline/sample data by default' in Settings."
                : " No matches were returned. Results may be cached; use Refresh search to query Marketstack again.";
        }
        Status = result.Data.Total == 0 ? "No matching tickers." : "Search complete.";
    }

    private void ApplyTickerOnUi(MarketSnapshot<Ticker> result, string symbol)
    {
        Detail = result.Data;
        DetailStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"Ticker: {symbol}.");
        Status = "Ticker details loaded.";
    }

    private void ApplyHistoryOnUi(
        EvaluatedHistory history, string symbol, string? exchange, DateOnly from, DateOnly to, string context)
    {
        var result = history.Snapshot;
        _historySnapshot = result;
        History = result.Data.Items;
        _historyOffset = result.Data.Offset + result.Data.Count;
        _historyContext = context;
        HistoryHasNext = result.Data.HasNext;
        HistoryStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"{symbol} ({exchange}) EOD {from:yyyy-MM-dd} to {to:yyyy-MM-dd}; {result.Data.Count} of {result.Data.Total} rows.");
        Status = history.AlertEvaluationFailed
            ? "History loaded, but local alert evaluation failed. Check local workspace storage."
            : "History loaded.";
    }

    private void SetProgressOnUi(double? value)
    {
        _progress = value;
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(ProgressValue));
    }

    private void ApplyRequestErrorOnUi(string operation, Exception ex) =>
        Status = $"{operation} failed: " +
            (ex is MarketDataException or ArgumentException ? ex.Message : "Local data or credential storage could not be accessed.") +
            " Previously displayed data may be stale.";

    private void BeginOperationOnUi()
    {
        _activeOperations++;
        IsBusy = true;
    }

    private void FinishOperationOnUi()
    {
        _activeOperations--;
        IsBusy = _activeOperations != 0;
    }

    private void FinishRequestOnUi()
    {
        _requestInProgress = false;
        FinishOperationOnUi();
    }

    private void ApplyBudgetOnUi(int used) =>
        BudgetStatus = $"Local estimate: {used}/{_budget.Limit} requests this UTC month. Provider dashboard is authoritative; other apps are not counted.";

    private void ApplyBudgetErrorOnUi() =>
        BudgetStatus = "Request ledger unavailable; live requests are blocked until it is accessible.";

    #endregion

    #region TaskRunner calls

    private Task LoadWatchlistsAsync() => RunWatchlistAsync(ReadWatchlistsWorkAsync, SelectedWatchlist?.Id, "Local watchlists loaded.");

    private Task AddToWatchlistAsync()
    {
        if (SelectedTicker is null || SelectedWatchlist is null)
        {
            WatchlistStatus = "Select a ticker and a local watchlist first.";
            return Task.CompletedTask;
        }
        var id = SelectedWatchlist.Id;
        var entry = new WatchlistEntry(SelectedTicker.Symbol, SelectedTicker.Exchange);
        return RunWatchlistAsync(token => AddWatchlistEntryWorkAsync(id, entry, token), id, "Listing added to the selected watchlist.");
    }

    private async Task RunWatchlistAsync(Func<CancellationToken, Task<LocalWorkspace>> work, Guid? selectedId, string status)
    {
        if (_workspace is null) { WatchlistStatus = "Local watchlists are unavailable."; return; }
        BeginOperationOnUi();
        try { await _taskRunner.ExecuteAsync(work, result => ApplyWatchlistsOnUi(result, selectedId, status)); }
        catch (LocalWorkspaceConflictException ex) { WatchlistStatus = ex.Message; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            WatchlistStatus = "Local watchlists could not be accessed or are invalid.";
        }
        finally { FinishOperationOnUi(); }
    }

    private async Task ExportHistoryAsync()
    {
        if (_historySnapshot is null || _historySnapshot.Data.Items.Count == 0) { Status = "Load history before exporting."; return; }
        if (_csvPicker is null) { Status = "CSV export is unavailable."; return; }
        var path = _csvPicker.PickPath();
        if (path is null) return;
        var csv = HistoryCsv.Create(_historySnapshot);
        BeginOperationOnUi();
        try { await _taskRunner.ExecuteAsync(token => WriteHistoryCsvWorkAsync(path, csv, token), HistoryExportedOnUi); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = "History CSV could not be saved to the selected location.";
        }
        finally { FinishOperationOnUi(); }
    }

    private async Task RestoreCatalogAsync(int generation, bool sample)
    {
        var originalQueryVersion = _queryVersion;
        BeginOperationOnUi();
        try
        {
            await _taskRunner.ExecuteAsync(
                asyncWork: token => ReadCachedCatalogWorkAsync(sample, token),
                uiContinuation: result => ApplyCachedCatalogOnUi(result, generation, sample, originalQueryVersion));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            await _taskRunner.ExecuteOnUIOnly(() => ApplyCachedCatalogErrorOnUi(generation, sample));
        }
        finally
        {
            await _taskRunner.ExecuteOnUIOnly(FinishOperationOnUi);
        }
    }

    private Task BrowseAsync()
    {
        if (_requestInProgress) { Status = "Wait for the current request to finish."; return Task.CompletedTask; }
        Query = "";
        return SearchAsync(false, false);
    }

    private Task SearchAsync(bool refresh, bool next)
    {
        var query = Query.Trim();
        var sample = _settings.UseSampleData;
        // Selecting a result changes the editable picker text, not the search being paged.
        if (next && ((_selectedSearchSymbol is not null &&
            string.Equals(query, _selectedSearchSymbol, StringComparison.OrdinalIgnoreCase)) ||
            _restoredQueryVersion == _queryVersion))
            query = _searchQuery;
        var context = $"{sample}|{query.ToUpperInvariant()}";
        if (next && (!SearchHasNext || context != _searchContext))
        {
            Status = "Search terms or mode changed. Start a new search.";
            return Task.CompletedTask;
        }
        if (_requestInProgress) { Status = "Wait for the current request to finish."; return Task.CompletedTask; }
        var generation = ++_searchGeneration;
        var offset = next ? _searchOffset : 0;
        return RunRequestWithProgressThenOnUiAsync("Search",
            token => SearchTickersWorkAsync(sample, query, offset, refresh, token),
            result => ApplySearchResultsOnUi(result, generation, sample, query, context));
    }

    private Task LoadDetailAsync(bool refresh)
    {
        if (SelectedTicker is null) { Status = "Select a ticker first."; return Task.CompletedTask; }
        var ticker = SelectedTicker;
        var sample = _settings.UseSampleData;
        return RunRequestWithProgressThenOnUiAsync("Ticker details",
            token => ReadTickerWorkAsync(sample, ticker.Symbol, refresh, token),
            result => ApplyTickerOnUi(result, ticker.Symbol));
    }

    private Task LoadHistoryAsync(bool refresh, bool next)
    {
        if (SelectedTicker is null) { Status = "Select a ticker first."; return Task.CompletedTask; }
        var symbol = SelectedTicker.Symbol;
        var exchange = SelectedTicker.Exchange;
        var from = DateOnly.FromDateTime(From);
        var to = DateOnly.FromDateTime(To);
        var sample = _settings.UseSampleData;
        var context = $"{sample}|{symbol}|{exchange}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}";
        if (next && (!HistoryHasNext || context != _historyContext))
        {
            Status = "Ticker, dates, or mode changed. Load history again.";
            return Task.CompletedTask;
        }
        var offset = next ? _historyOffset : 0;
        return RunRequestWithProgressThenOnUiAsync("History",
            token => ReadHistoryWorkAsync(sample, symbol, exchange, from, to, offset, refresh, token),
            result => ApplyHistoryOnUi(result, symbol, exchange, from, to, context));
    }

    private async Task RunRequestWithProgressThenOnUiAsync<TResult>(
        string operation, Func<CancellationToken, Task<TResult>> asyncWork, Action<TResult> applyOnUi)
    {
        if (_requestInProgress) { Status = "Wait for the current request to finish."; return; }
        _requestInProgress = true;
        BeginOperationOnUi();
        Status = "Loading...";
        try
        {
            await _taskRunner.ExecuteAsync(
                asyncWork: asyncWork, uiContinuation: applyOnUi, onProgress: SetProgressOnUi);
        }
        catch (Exception ex) when (ex is MarketDataException or ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            await _taskRunner.ExecuteOnUIOnly(() => ApplyRequestErrorOnUi(operation, ex));
        }
        finally
        {
            try { await UpdateBudgetAsync(); }
            finally { await _taskRunner.ExecuteOnUIOnly(FinishRequestOnUi); }
        }
    }

    private async Task CheckUsageAsync()
    {
        BeginOperationOnUi();
        try { await UpdateBudgetAsync(); }
        finally { await _taskRunner.ExecuteOnUIOnly(FinishOperationOnUi); }
    }

    private async Task UpdateBudgetAsync()
    {
        try
        {
            await _taskRunner.ExecuteAsync(
                asyncWork: ReadBudgetWorkAsync, uiContinuation: ApplyBudgetOnUi);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            await _taskRunner.ExecuteOnUIOnly(ApplyBudgetErrorOnUi);
        }
    }

    #endregion

    private static string Describe(string source, DateTimeOffset retrieved, bool stale, string context) =>
        $"{context} Source: {source}; retrieved {retrieved.LocalDateTime:g} local time{(stale ? " (stale; refresh manually)" : "")}.";
}
