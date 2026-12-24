using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class ReferencePageTests
{
    [Fact]
    public async Task LoadsOnlyCachedCatalogAndLabelsSystemReferenceData()
    {
        var client = new CachedOnlyMarketData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new ReferencePageViewModel(client, settings, TestTaskRunner.Create());
        await viewModel.RefreshAsync();
        Assert.Equal(1, client.CacheReads);
        Assert.Equal("XNAS", Assert.Single(viewModel.Results).Code);
        Assert.Contains("not a complete exchange directory", viewModel.Status);
        Assert.Contains("stale", viewModel.Status);
        viewModel.Category = "Currencies";
        viewModel.Query = "USD";
        viewModel.SearchCommand.Execute(null);
        Assert.Contains(viewModel.Results, item => item.Code == "USD");
        Assert.Contains("not Marketstack", viewModel.Status);
        viewModel.Category = "Timezones";
        viewModel.Query = "";
        viewModel.SearchCommand.Execute(null);
        Assert.NotEmpty(viewModel.Results);
        Assert.Equal(1, client.CacheReads);
    }

    [Fact]
    public async Task ProviderResultIsDiscardedWhenModeChangesDuringLoad()
    {
        var source = new PendingReferenceData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var page = new ReferencePageViewModel(new CachedOnlyMarketData(), settings, TestTaskRunner.Create(), source);
        var pending = page.LoadProviderCommand.ExecuteAsync();
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        settings.UseSampleData = true;
        source.Complete.TrySetResult(new(new([new MarketReference("XNAS", "Fixture", "")], 0, 1, 1), "Marketstack v2", DateTimeOffset.UtcNow, false));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(page.Results);
        Assert.Contains("not applied", page.Status);
    }

    [Fact]
    public async Task CancellingReferenceRequestReportsQuotaAndClearsBusyState()
    {
        var source = new PendingReferenceData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var page = new ReferencePageViewModel(new CachedOnlyMarketData(), settings, TestTaskRunner.Create(), source);
        var pending = page.LoadProviderCommand.ExecuteAsync();
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        page.CancelCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("cancelled", page.Status);
        Assert.Contains("quota", page.Status);
        Assert.False(page.IsBusy);
        Assert.False(page.IsRequestActive);
    }

    private sealed class PendingReferenceData : IReferenceDataService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<MarketPage<MarketReference>>> Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<MarketSnapshot<MarketPage<MarketReference>>?> GetCachedReferenceAsync(ReferenceCategory category, int offset, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<MarketReference>>?>(null);
        public async Task<MarketSnapshot<MarketPage<MarketReference>>> GetReferenceAsync(ReferenceCategory category, int offset, bool refresh, CancellationToken token)
        {
            Started.TrySetResult();
            return await Complete.Task.WaitAsync(token);
        }
    }

    private sealed class CachedOnlyMarketData : IMarketDataService
    {
        public int CacheReads { get; private set; }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token)
        {
            CacheReads++;
            var tickers = new[] { new Ticker("ABC", "Fixture", "XNAS") };
            return Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(new(new(tickers, 0, 1, 1), "fixture", DateTimeOffset.UtcNow, true));
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected provider request");
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected provider request");
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected provider request");
    }
}
