using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class TickerSearchProgressTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchShowsProgressUntilFinishedAndRejectsOverlappingRequests(bool fail)
    {
        var service = new PendingMarketData();
        var viewModel = new TickerSearchPageViewModel(
            service, new SettingsPageViewModel(new TestSettingsStore(new AppSettings())),
            new TestBudget(), TestTaskRunner.Create());

        var search = viewModel.SearchCommand.ExecuteAsync();
        Assert.True(viewModel.IsBusy);
        Assert.True(viewModel.IsProgressIndeterminate);
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await viewModel.RefreshSearchCommand.ExecuteAsync();
        Assert.Equal(1, service.SearchCalls);
        Assert.True(viewModel.IsBusy);
        await viewModel.BrowseCommand.ExecuteAsync();
        Assert.Equal("DEMO", viewModel.Query);
        Assert.Equal(1, service.SearchCalls);
        Assert.True(viewModel.IsBusy);

        if (fail)
            service.Result.SetException(new IOException("storage failed"));
        else
            service.Result.SetResult(new MarketSnapshot<MarketPage<Ticker>>(
                new MarketPage<Ticker>([new Ticker("DEMO", "Demo")], 0, 1, 1),
                "Sample", DateTimeOffset.UtcNow, false));

        await search;
        Assert.False(viewModel.IsBusy);
        Assert.Equal(fail ? "Search failed: Local data or credential storage could not be accessed. Previously displayed data may be stale." : "Search complete.", viewModel.Status);
    }

    [Fact]
    public async Task DelayedCatalogDoesNotOverwriteAnExplicitSearch()
    {
        var service = new DelayedCatalogData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(settings: settings, marketData: service, budget: new TestBudget(), taskRunner: TestTaskRunner.Create());
        var restoring = viewModel.InitializeCatalogAsync();
        viewModel.Query = "NEW";
        await viewModel.SearchCommand.ExecuteAsync();
        service.SampleCatalog.SetResult(Catalog("OLD", "Synthetic sample"));
        await restoring;

        Assert.Equal("NEW", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("NEW", viewModel.Query);
        Assert.Equal(1, service.SearchCalls);
    }

    [Fact]
    public async Task DelayedCatalogPreservesTextEnteredWhileLoading()
    {
        var service = new DelayedCatalogData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), TestTaskRunner.Create());
        var restoring = viewModel.InitializeCatalogAsync();
        viewModel.Query = "typed";
        service.SampleCatalog.SetResult(new MarketSnapshot<MarketPage<Ticker>>(
            new MarketPage<Ticker>([new Ticker("DEMO", "Synthetic", "SAMPLE")], 0, 1, 2),
            "Synthetic sample", DateTimeOffset.UtcNow, false));
        await restoring;

        Assert.Equal("typed", viewModel.Query);
        Assert.Equal("DEMO", Assert.Single(viewModel.Results).Symbol);
        await viewModel.NextSearchCommand.ExecuteAsync();
        Assert.Contains("Search terms or mode changed", viewModel.Status);
        Assert.Equal(0, service.SearchCalls);
    }

    [Fact]
    public async Task DelayedCatalogCannotOverwriteTheNewMode()
    {
        var service = new DelayedCatalogData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), TestTaskRunner.Create()) { Query = "KEEP" };
        var restoring = viewModel.InitializeCatalogAsync();
        var newModeLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.SearchStatus) && viewModel.SearchStatus.Contains("Marketstack v2"))
                newModeLoaded.TrySetResult();
        };
        settings.UseSampleData = false;
        service.SampleCatalog.SetResult(Catalog("DEMO", "Synthetic sample"));
        await restoring;
        await newModeLoaded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("LIVE", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("KEEP", viewModel.Query);
        Assert.Contains("Marketstack v2", viewModel.SearchStatus);
        Assert.Equal(0, service.SearchCalls);
    }

    [Fact]
    public async Task InFlightSearchCannotPopulateTheNewMode()
    {
        var service = new PendingMarketData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), TestTaskRunner.Create());
        await viewModel.InitializeCatalogAsync();
        var search = viewModel.SearchCommand.ExecuteAsync();
        settings.UseSampleData = false;
        service.Result.SetResult(Catalog("DEMO", "Synthetic sample"));
        await search;

        Assert.Empty(viewModel.Results);
        Assert.Contains("data mode changed", viewModel.Status);
        Assert.Contains("Browse symbols", viewModel.SearchStatus);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BusyIncludesOverlappingCacheAndSearchUntilBothFinish(bool finishCacheFirst)
    {
        var service = new OverlappingMarketData();
        var viewModel = new TickerSearchPageViewModel(service,
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new TestBudget(), TestTaskRunner.Create());
        var restore = viewModel.InitializeCatalogAsync();
        Assert.True(viewModel.IsBusy);
        var search = viewModel.SearchCommand.ExecuteAsync();
        await service.SearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(viewModel.IsBusy);

        if (finishCacheFirst)
        {
            service.Catalog.SetResult(Catalog("OLD", "Synthetic sample"));
            await restore;
            Assert.True(viewModel.IsBusy);
            service.Search.SetResult(Catalog("NEW", "Synthetic sample"));
            await search;
        }
        else
        {
            service.Search.SetResult(Catalog("NEW", "Synthetic sample"));
            await search;
            Assert.True(viewModel.IsBusy);
            service.Catalog.SetResult(Catalog("OLD", "Synthetic sample"));
            await restore;
        }

        Assert.False(viewModel.IsBusy);
        Assert.Equal("NEW", Assert.Single(viewModel.Results).Symbol);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BusyCoversUsageReadAndClearsAfterSuccessFailureOrCancellation(int outcome)
    {
        var budget = new PendingBudget();
        var viewModel = new TickerSearchPageViewModel(new PendingMarketData(),
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), budget, TestTaskRunner.Create());
        var usage = viewModel.CheckUsageCommand.ExecuteAsync();
        Assert.True(viewModel.IsBusy);
        await budget.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (outcome == 1) budget.Result.SetException(new IOException("ledger failed"));
        else if (outcome == 2) budget.Result.SetCanceled();
        else budget.Result.SetResult(2);
        if (outcome == 2)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => usage);
        else
            await usage;

        Assert.False(viewModel.IsBusy);
        if (outcome != 2)
            Assert.Contains(outcome == 1 ? "ledger unavailable" : "2/100", viewModel.BudgetStatus);
    }

    private static MarketSnapshot<MarketPage<Ticker>> Catalog(string symbol, string source) =>
        new(new MarketPage<Ticker>([new Ticker(symbol, symbol, "XNAS")], 0, 1, 1), source, DateTimeOffset.UtcNow, false);

    private sealed class TestBudget : IRequestBudget
    {
        public int Limit => 100;
        public Task<int> GetUsedAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class PendingBudget : IRequestBudget
    {
        public int Limit => 100;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> GetUsedAsync(CancellationToken cancellationToken = default)
        {
            Started.SetResult();
            return Result.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class OverlappingMarketData : IMarketDataService
    {
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>?> Catalog { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>> Search { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => Catalog.Task;
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            SearchStarted.SetResult();
            return Search.Task;
        }
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class DelayedCatalogData : IMarketDataService
    {
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>?> SampleCatalog { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SearchCalls { get; private set; }

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            useSample ? SampleCatalog.Task : Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(Catalog("LIVE", "Marketstack v2"));
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            SearchCalls++;
            return Task.FromResult(Catalog(query, useSample ? "Synthetic sample" : "Marketstack v2"));
        }
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class PendingMarketData : IMarketDataService
    {
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SearchCalls { get; private set; }

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(null);

        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            SearchCalls++;
            Started.TrySetResult();
            return Result.Task.WaitAsync(token);
        }

        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
