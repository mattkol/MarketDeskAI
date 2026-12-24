using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class ComparePageTests
{
    [Theory]
    [InlineData(2026, 9, 24, 2026, 9, 24)]
    [InlineData(2026, 9, 25, 2026, 9, 25)]
    [InlineData(2026, 12, 24, 2026, 9, 25)]
    [InlineData(2027, 9, 25, 2026, 9, 25)]
    [InlineData(2027, 9, 26, 2026, 9, 26)]
    [InlineData(2028, 2, 29, 2027, 2, 28)]
    public async Task DefaultStartIsEditableAndStaysWithinSupportedRange(
        int year, int month, int day, int expectedYear, int expectedMonth, int expectedDay)
    {
        var today = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        var page = new ComparePageViewModel(new FixtureMarketData(block: false),
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create(),
            new Picker(), new FixtureAlerts(), clock: new FixedClock(new DateTimeOffset(today)));
        Assert.Equal(new DateTime(expectedYear, expectedMonth, expectedDay), page.From);
        Assert.Equal(today.Date, page.To);
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        page.From = today.AddDays(-1);
        Assert.Equal(today.AddDays(-1), page.From);
        Assert.Empty(page.Results);
    }

    [Fact]
    public async Task CancellingComparisonStopsWorkAndReportsQuotaCaveat()
    {
        var client = new FixtureMarketData(block: true);
        var page = CreatePage(client, new FixtureAlerts());
        var task = page.CompareCommand.ExecuteAsync();
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        page.CancelCommand.Execute(null);
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(page.IsBusy);
        Assert.Contains("cancelled", page.Status);
        Assert.Contains("quota", page.Status);
        Assert.Empty(page.Results);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task AlertStorageFailureDoesNotDiscardSuccessfulComparison()
    {
        var client = new FixtureMarketData(block: false);
        var page = CreatePage(client, new FixtureAlerts(fail: true));
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        Assert.Contains("alert evaluation failed", page.Status);
        Assert.Equal(2, client.Calls);
    }

    [Fact]
    public async Task ComparisonShowsActionableProviderFailure()
    {
        var client = new FixtureMarketData(block: false)
        {
            Error = new MarketDataException(MarketDataError.QuotaExhausted, "The local monthly request budget is exhausted.")
        };
        var page = CreatePage(client, new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        Assert.Contains("local monthly request budget is exhausted", page.Status);
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task ComparisonWarnsWhenCurrencyIsMissingInsteadOfFailing()
    {
        var page = CreatePage(new FixtureMarketData(block: false) { MissingCurrency = true }, new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        Assert.Contains("currency consistency cannot be verified", page.CurrencyStatus);
        Assert.Equal(2, page.Results.Count);
        Assert.All(page.Results, item => Assert.Equal("Unknown", item.CurrencyDisplay));
        await page.LoadNextPageCommand.ExecuteAsync();
        Assert.Contains("currency consistency cannot be verified", page.CurrencyStatus);
        page.Listings = "AAA@SAMPLE, BBB@SAMPLE";
        Assert.Empty(page.CurrencyStatus);
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task MixedCurrencySuggestsExplicitStartDateWithoutRequestingData()
    {
        var data = new CurrencyConflictMarketData();
        var page = CreatePage(data, new FixtureAlerts());
        page.Listings = "AAPL@XNAS, MSFT@XNAS";
        page.From = DateTime.UtcNow.Date.AddDays(-10);
        await page.CompareCommand.ExecuteAsync();
        Assert.Contains("EUR on", page.Status);
        Assert.Contains("USD on", page.Status);
        Assert.True(page.HasSuggestedStart);
        Assert.Equal(2, data.Calls);

        page.UseSuggestedStartCommand.Execute(null);
        Assert.Equal(DateTime.UtcNow.Date.AddDays(-3), page.From);
        Assert.Equal(2, data.Calls);
        Assert.False(page.HasSuggestedStart);
        Assert.Contains("Check local usage", page.Status);

        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        Assert.All(page.Results, item => Assert.Equal("USD", item.Currency));
    }

    [Fact]
    public async Task MixedCurrencySuggestionIsDiscardedWhenInputsChangeDuringLoading()
    {
        var data = new CurrencyConflictMarketData { BlockSecond = true };
        var page = CreatePage(data, new FixtureAlerts());
        page.Listings = "AAPL@XNAS, MSFT@XNAS";
        page.From = DateTime.UtcNow.Date.AddDays(-10);
        var loading = page.CompareCommand.ExecuteAsync();
        await data.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        page.Listings = "DEMO@SAMPLE, EXAMPLE@SAMPLE";
        data.ReleaseSecond.TrySetResult();
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(page.HasSuggestedStart);
        Assert.Contains("not applied", page.Status);
    }

    [Fact]
    public async Task CanLoadMorePagesWhenFirstPagesHaveNoSharedDates()
    {
        var client = new PagedMarketData();
        var page = CreatePage(client, new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        Assert.Empty(page.Results);
        Assert.Equal(2, page.MorePages.Count);
        Assert.Contains("Partial", page.CoverageStatus);
        Assert.Equal(2, client.Calls);

        await page.LoadNextPageCommand.ExecuteAsync();
        Assert.Empty(page.Results);
        page.SelectedPage = Assert.Single(page.MorePages);
        await page.LoadNextPageCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        Assert.All(page.Results, result => Assert.Equal(100m, Assert.Single(result.Points).Normalized));
        Assert.Empty(page.MorePages);
        Assert.Contains("All pages", page.CoverageStatus);
        Assert.Equal(4, client.Calls);
        await page.LoadNextPageCommand.ExecuteAsync();
        Assert.Equal(4, client.Calls);
    }

    [Fact]
    public async Task ChangingInputsInvalidatesLoadedPages()
    {
        var page = CreatePage(new PagedMarketData(), new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        Assert.NotEmpty(page.MorePages);
        page.Listings = "AAA@SAMPLE, BBB@SAMPLE";
        Assert.Empty(page.MorePages);
        Assert.Empty(page.Results);
        Assert.Contains("new comparison", page.Status);
    }

    [Fact]
    public async Task CancellingNextPageKeepsEarlierResults()
    {
        var client = new PagedMarketData { BlockNext = true };
        var page = CreatePage(client, new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        var pending = page.LoadNextPageCommand.ExecuteAsync();
        await client.NextStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        page.CancelCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, page.MorePages.Count);
        Assert.Contains("cancelled", page.Status);
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task ChangedTotalDoesNotReplaceLoadedPages()
    {
        var client = new PagedMarketData { ChangeTotal = true };
        var page = CreatePage(client, new FixtureAlerts());
        await page.CompareCommand.ExecuteAsync();
        await page.LoadNextPageCommand.ExecuteAsync();
        Assert.Contains("pagination changed", page.Status);
        Assert.Equal(2, page.MorePages.Count);
    }

    [Fact]
    public async Task MarketstackComparisonRequiresAnExplicitLocalUsagePreview()
    {
        var client = new PagedMarketData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var page = new ComparePageViewModel(client, settings, TestTaskRunner.Create(), new Picker(), new FixtureAlerts(), new FixtureBudget());
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(0, client.Calls);
        Assert.Contains("Check local usage", page.Status);
        await page.CheckUsageCommand.ExecuteAsync();
        Assert.Contains("7 of 100", page.BudgetStatus);
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, client.Calls);
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, client.Calls);
    }

    private static ComparePageViewModel CreatePage(IMarketDataService data, IAlertEvaluator alerts) =>
        new(data, new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create(), new Picker(), alerts);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Picker : ISaveCsvPicker { public string? PickPath() => null; }
    private sealed class FixtureBudget : IRequestBudget
    {
        public int Limit => 100;
        public Task<int> GetUsedAsync(CancellationToken cancellationToken = default) => Task.FromResult(7);
    }
    private sealed class CurrencyConflictMarketData : IMarketDataService
    {
        public int Calls { get; private set; }
        public bool BlockSecond { get; init; }
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSecond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Calls++;
            if (BlockSecond && symbol == "MSFT")
            {
                SecondStarted.TrySetResult();
                await ReleaseSecond.Task.WaitAsync(token);
            }
            var bars = Enumerable.Range(2, 3).Select(daysAgo =>
            {
                var date = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-daysAgo), TimeSpan.Zero);
                var currency = symbol == "MSFT" && daysAgo == 4 ? "EUR" : "USD";
                return new EodBar(date, null, null, null, 100, 10, symbol, currency, exchange);
            }).Where(bar => DateOnly.FromDateTime(bar.Date.Date) >= from && DateOnly.FromDateTime(bar.Date.Date) <= to).ToArray();
            return new(new(bars, 0, bars.Length, bars.Length), "fixture", DateTimeOffset.UtcNow, false);
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class PagedMarketData : IMarketDataService
    {
        public int Calls { get; private set; }
        public bool BlockNext { get; init; }
        public bool ChangeTotal { get; init; }
        public TaskCompletionSource NextStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Calls++;
            if (offset > 0 && BlockNext)
            {
                NextStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            var day = offset == 1 ? 2 : symbol == "DEMO" ? 3 : 1;
            var bar = new EodBar(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-day), TimeSpan.Zero), null, null, null, 100, 10, symbol, "USD", exchange);
            return new(new([bar], offset, 1, ChangeTotal && offset > 0 ? 3 : 2), "fixture", DateTimeOffset.UtcNow, false);
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class FixtureAlerts(bool fail = false) : IAlertEvaluator
    {
        public Task EvaluateAsync(bool useSampleData, string symbol, string? exchange, MarketSnapshot<MarketPage<EodBar>> snapshot, CancellationToken token) =>
            fail ? Task.FromException(new IOException("fixture")) : Task.CompletedTask;
    }
    private sealed class FixtureMarketData(bool block) : IMarketDataService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }
        public MarketDataException? Error { get; init; }
        public bool MissingCurrency { get; init; }
        public async Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Calls++;
            Started.TrySetResult();
            if (block) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            if (Error is not null) throw Error;
            var bar = new EodBar(DateTimeOffset.UtcNow, null, null, null, 100, 10, symbol, MissingCurrency ? null : "USD", exchange);
            return new(new([bar], 0, 1, 1), "fixture", DateTimeOffset.UtcNow, false);
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }
}
