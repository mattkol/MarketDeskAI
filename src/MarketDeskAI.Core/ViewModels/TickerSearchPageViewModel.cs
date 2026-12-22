using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using MarketDeskAI.Core.Infrastructure.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class TickerSearchPageViewModel : PageViewModel
{
    private readonly MarketDataService _marketData;
    private readonly SettingsPageViewModel _settings;
    private readonly RequestBudget _budget;
    private string _query = "DEMO";
    private Ticker? _selectedTicker;
    private Ticker? _detail;
    private string _status = "Choose a ticker and use the buttons to load data. No automatic requests are made.";
    private string _searchStatus = "No search results loaded.";
    private string _detailStatus = "No ticker details loaded.";
    private string _historyStatus = "No history loaded.";
    private string _budgetStatus = "Local usage has not been read.";
    private string _searchContext = "";
    private string _historyContext = "";
    private int _searchOffset;
    private int _historyOffset;
    private bool _searchHasNext;
    private bool _historyHasNext;
    private DateTime _from = DateTime.UtcNow.Date.AddMonths(-3);
    private DateTime _to = DateTime.UtcNow.Date;
    private IReadOnlyList<EodBar> _history = Array.Empty<EodBar>();
    private bool _busy;

    public TickerSearchPageViewModel(MarketDataService marketData, SettingsPageViewModel settings, RequestBudget budget)
        : base(PageCatalog.All.Single(page => page.Id == "ticker-search"))
    {
        _marketData = marketData;
        _settings = settings;
        _budget = budget;
        _settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsPageViewModel.UseSampleData)) OnPropertyChanged(nameof(ModeStatus));
        };
        SearchCommand = new AsyncRelayCommand(() => SearchAsync(false, false));
        RefreshSearchCommand = new AsyncRelayCommand(() => SearchAsync(true, false));
        NextSearchCommand = new AsyncRelayCommand(() => SearchAsync(false, true));
        DetailCommand = new AsyncRelayCommand(() => LoadDetailAsync(false));
        RefreshDetailCommand = new AsyncRelayCommand(() => LoadDetailAsync(true));
        HistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(false, false));
        RefreshHistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(true, false));
        NextHistoryCommand = new AsyncRelayCommand(() => LoadHistoryAsync(false, true));
        CheckUsageCommand = new AsyncRelayCommand(UpdateBudgetAsync);
    }

    public string Query { get => _query; set => SetProperty(ref _query, value); }
    public Ticker? SelectedTicker { get => _selectedTicker; set => SetProperty(ref _selectedTicker, value); }
    public Ticker? Detail { get => _detail; private set => SetProperty(ref _detail, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string SearchStatus { get => _searchStatus; private set => SetProperty(ref _searchStatus, value); }
    public string DetailStatus { get => _detailStatus; private set => SetProperty(ref _detailStatus, value); }
    public string HistoryStatus { get => _historyStatus; private set => SetProperty(ref _historyStatus, value); }
    public string ModeStatus => _settings.UseSampleData ? "Mode: synthetic offline sample data" : "Mode: Marketstack (requests use your saved key)";
    public string BudgetStatus { get => _budgetStatus; private set => SetProperty(ref _budgetStatus, value); }
    public bool SearchHasNext { get => _searchHasNext; private set => SetProperty(ref _searchHasNext, value); }
    public bool HistoryHasNext { get => _historyHasNext; private set => SetProperty(ref _historyHasNext, value); }
    public DateTime From { get => _from; set => SetProperty(ref _from, value); }
    public DateTime To { get => _to; set => SetProperty(ref _to, value); }
    public IReadOnlyList<EodBar> History { get => _history; private set => SetProperty(ref _history, value); }
    public ObservableCollection<Ticker> Results { get; } = [];
    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand RefreshSearchCommand { get; }
    public AsyncRelayCommand NextSearchCommand { get; }
    public AsyncRelayCommand DetailCommand { get; }
    public AsyncRelayCommand RefreshDetailCommand { get; }
    public AsyncRelayCommand HistoryCommand { get; }
    public AsyncRelayCommand RefreshHistoryCommand { get; }
    public AsyncRelayCommand NextHistoryCommand { get; }
    public AsyncRelayCommand CheckUsageCommand { get; }

    private async Task SearchAsync(bool refresh, bool next)
    {
        var query = Query.Trim();
        var sample = _settings.UseSampleData;
        var context = $"{sample}|{query.ToUpperInvariant()}";
        if (next && (!SearchHasNext || context != _searchContext))
        {
            Status = "Search terms or mode changed. Start a new search.";
            return;
        }
        var offset = next ? _searchOffset : 0;
        await RunAsync(async () =>
        {
            var result = await _marketData.SearchAsync(sample, query, offset, refresh, CancellationToken.None);
            Results.Clear();
            foreach (var ticker in result.Data.Items) Results.Add(ticker);
            _searchOffset = result.Data.Offset + result.Data.Count;
            _searchContext = context;
            SearchHasNext = result.Data.HasNext;
            SearchStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"Search: {query}; {result.Data.Count} of {result.Data.Total} results.");
            Status = "Search complete.";
        });
    }

    private async Task LoadDetailAsync(bool refresh)
    {
        if (SelectedTicker is null) { Status = "Select a ticker first."; return; }
        var ticker = SelectedTicker;
        await RunAsync(async () =>
        {
            var result = await _marketData.GetTickerAsync(_settings.UseSampleData, ticker.Symbol, refresh, CancellationToken.None);
            Detail = result.Data;
            DetailStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"Ticker: {ticker.Symbol}.");
            Status = "Ticker details loaded.";
        });
    }

    private async Task LoadHistoryAsync(bool refresh, bool next)
    {
        if (SelectedTicker is null) { Status = "Select a ticker first."; return; }
        var symbol = SelectedTicker.Symbol;
        var exchange = SelectedTicker.Exchange;
        var from = DateOnly.FromDateTime(From);
        var to = DateOnly.FromDateTime(To);
        var sample = _settings.UseSampleData;
        var context = $"{sample}|{symbol}|{exchange}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}";
        if (next && (!HistoryHasNext || context != _historyContext))
        {
            Status = "Ticker, dates, or mode changed. Load history again.";
            return;
        }
        var offset = next ? _historyOffset : 0;
        await RunAsync(async () =>
        {
            var result = await _marketData.GetHistoryAsync(sample, symbol, exchange, from, to, offset, refresh, CancellationToken.None);
            History = result.Data.Items;
            _historyOffset = result.Data.Offset + result.Data.Count;
            _historyContext = context;
            HistoryHasNext = result.Data.HasNext;
            HistoryStatus = Describe(result.Source, result.RetrievedAt, result.IsStale, $"{symbol} ({exchange}) EOD {from:yyyy-MM-dd} to {to:yyyy-MM-dd}; {result.Data.Count} of {result.Data.Total} rows.");
            Status = "History loaded.";
        });
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) { Status = "Wait for the current request to finish."; return; }
        _busy = true;
        Status = "Loading...";
        try { await action(); }
        catch (Exception ex) when (ex is MarketDataException or ArgumentException or IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            Status = (ex is MarketDataException or ArgumentException ? ex.Message : "Local data or credential storage could not be accessed.") + " Previously displayed data may be stale.";
        }
        finally
        {
            await UpdateBudgetAsync();
            _busy = false;
        }
    }

    private async Task UpdateBudgetAsync()
    {
        try
        {
            var used = await _budget.GetUsedAsync();
            BudgetStatus = $"Local estimate: {used}/{RequestBudget.MonthlyLimit} requests this UTC month. Provider dashboard is authoritative; other apps are not counted.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            BudgetStatus = "Request ledger unavailable; live requests are blocked until it is accessible.";
        }
    }

    private static string Describe(string source, DateTimeOffset retrieved, bool stale, string context) =>
        $"{context} Source: {source}; retrieved {retrieved.LocalDateTime:g} local time{(stale ? " (stale; refresh manually)" : "")}.";
}
