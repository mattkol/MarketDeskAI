using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class PortfolioTests
{
    [Fact]
    public void ValuationUsesQuantityAndCostAndDoesNotConvertCurrency()
    {
        var holding = new Holding(Guid.NewGuid(), "ABC", "XNAS", 2m, 20m, "USD");
        var quote = new PortfolioQuote(30m, "USD", DateTimeOffset.UtcNow, "Fixture", DateTimeOffset.UtcNow, false);
        var row = PortfolioValuation.Row(holding, quote);
        Assert.Equal(60m, row.MarketValue);
        Assert.Equal(20m, row.Gain);
        Assert.Equal(50m, row.GainPercent);
        Assert.Null(PortfolioValuation.Row(holding, quote with { Currency = "EUR" }).MarketValue);
        Assert.Null(PortfolioValuation.Row(holding with { CostPerUnit = 0 }, quote).GainPercent);
    }

    [Fact]
    public void IncompleteCurrencyTotalsDoNotPretendToIncludeUnpricedHoldings()
    {
        var first = new Holding(Guid.NewGuid(), "ABC", null, 2, 20, "USD");
        var second = new Holding(Guid.NewGuid(), "DEF", null, 1, 10, "USD");
        var quote = new PortfolioQuote(30, "USD", DateTimeOffset.UtcNow, "Fixture", DateTimeOffset.UtcNow, false);
        var summary = Assert.Single(PortfolioValuation.Summarize([PortfolioValuation.Row(first, quote), PortfolioValuation.Row(second, null)]));
        Assert.Equal(50m, summary.Cost);
        Assert.Null(summary.MarketValue);
        Assert.Null(summary.Gain);
        Assert.Equal(1, summary.Unpriced);
    }

    [Fact]
    public async Task HoldingsPersistAndPriceLoadsOnlyOnExplicitAction()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var sample = new SampleMarketDataClient();
            var service = new MarketDataService(sample, sample, Path.Combine(directory, "cache"));
            var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
            var page = new PortfolioPageViewModel(new LocalWorkspaceStore(directory), service, settings, TestTaskRunner.Create());
            await page.InitializeAsync();
            page.Symbol = "DEMO";
            page.Exchange = "SAMPLE";
            page.Quantity = "2";
            page.CostPerUnit = "20";
            page.Currency = "USD";
            await page.SaveCommand.ExecuteAsync();
            Assert.Null(Assert.Single(page.Rows).MarketValue);
            Assert.False(Directory.Exists(Path.Combine(directory, "cache")));
            await page.LoadPriceCommand.ExecuteAsync();
            Assert.NotNull(Assert.Single(page.Rows).MarketValue);
            Assert.Contains("Synthetic sample", page.Rows[0].PriceStatus);
            var reopened = new PortfolioPageViewModel(new LocalWorkspaceStore(directory), service, settings, TestTaskRunner.Create());
            await reopened.InitializeAsync();
            Assert.Equal(2, Assert.Single(reopened.Rows).Holding.Quantity);
            Assert.Null(reopened.Rows[0].MarketValue);
            reopened.SelectedRow = reopened.Rows[0];
            reopened.Exchange = "OTHER";
            await reopened.SaveCommand.ExecuteAsync();
            await reopened.LoadPriceCommand.ExecuteAsync();
            Assert.Null(reopened.Rows[0].MarketValue);
            Assert.Contains("No usable close", reopened.Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PriceRequestCanBeCancelledWithoutLosingHolding()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            await store.UpdateAsync(state => state with
            {
                Holdings = [new Holding(Guid.NewGuid(), "DEMO", "SAMPLE", 2, 20, "USD")]
            });
            var data = new BlockingMarketData();
            var page = new PortfolioPageViewModel(store, data, new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create());
            await page.InitializeAsync();
            page.SelectedRow = page.Rows[0];
            var task = page.LoadPriceCommand.ExecuteAsync();
            await data.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            page.CancelPriceCommand.Execute(null);
            await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("cancelled", page.Status);
            Assert.False(page.IsBusy);
            Assert.Single((await store.ReadAsync()).Holdings);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private sealed class BlockingMarketData : IMarketDataService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The delay should only complete through cancellation.");
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }
}
