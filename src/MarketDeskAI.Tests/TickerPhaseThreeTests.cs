using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class TickerPhaseThreeTests
{
    [Fact]
    public async Task SelectedListingCanBeAddedAndVisibleHistoryExportedOffline()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            await store.UpdateAsync(state => state with { Watchlists = [new Watchlist(Guid.NewGuid(), "Research", [])] });
            var sample = new SampleMarketDataClient();
            var csv = Path.Combine(directory, "history.csv");
            var page = new TickerSearchPageViewModel(new MarketDataService(sample, sample, Path.Combine(directory, "cache")),
                new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new RequestBudget(Path.Combine(directory, "ledger.json")),
                TestTaskRunner.Create(), new AlertEvaluator(store), store, new Picker(csv))
            {
                SelectedTicker = new Ticker("DEMO", "Synthetic", "SAMPLE")
            };
            await page.LoadWatchlistsCommand.ExecuteAsync();
            await page.AddToWatchlistCommand.ExecuteAsync();
            await page.AddToWatchlistCommand.ExecuteAsync();
            var saved = Assert.Single((await store.ReadAsync()).Watchlists);
            Assert.Equal(new WatchlistEntry("DEMO", "SAMPLE"), Assert.Single(saved.Entries));
            Assert.Contains("already", page.WatchlistStatus);
            await page.HistoryCommand.ExecuteAsync();
            await page.ExportHistoryCommand.ExecuteAsync();
            var text = await File.ReadAllTextAsync(csv);
            Assert.Contains("Price currency,Volume (reported units),Source,Retrieved UTC,Stale", text);
            Assert.Contains("\"DEMO\",\"SAMPLE\"", text);
            Assert.Contains("\"Synthetic sample\"", text);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void HistoryCsvKeepsMissingValuesAndEscapesSpreadsheetText()
    {
        var bar = new EodBar(DateTimeOffset.UnixEpoch, null, 2, null, 1, null, "=symbol", null, "A,\"B");
        var snapshot = new MarketSnapshot<MarketPage<EodBar>>(new([bar], 0, 1, 1), "fixture", DateTimeOffset.UnixEpoch, true);
        var csv = HistoryCsv.Create(snapshot);
        Assert.Contains("\"'=symbol\",\"A,\"\"B\",,2,,1,\"\",,", csv);
        Assert.EndsWith(",true\r\n", csv);
    }

    private sealed class Picker(string path) : ISaveCsvPicker { public string? PickPath() => path; }
}
