using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Tests;

public sealed class AlertEvaluatorTests
{
    [Fact]
    public async Task EvaluatesStrictBoundariesAndRecordsSourceAndObservationDate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            var above = NewAlert(AlertCondition.CloseAbove, 110);
            var percent = NewAlert(AlertCondition.DailyChangeAbovePercent, 9);
            var disabled = NewAlert(AlertCondition.CloseBelow, 120) with { Enabled = false };
            var otherMode = NewAlert(AlertCondition.CloseBelow, 120) with { UseSampleData = false };
            await store.UpdateAsync(state => state with { Alerts = [above, percent, disabled, otherMode] });
            var date = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
            var snapshot = Snapshot(date, 110, 100, true);
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE", snapshot, default);
            var alerts = (await store.ReadAsync()).Alerts.ToDictionary(alert => alert.Id);
            Assert.False(alerts[above.Id].Triggered);
            Assert.True(alerts[percent.Id].Triggered);
            Assert.False(alerts[above.Id].DisplayTriggered);
            Assert.True(alerts[percent.Id].DisplayTriggered);
            Assert.Null(alerts[disabled.Id].EvaluatedAt);
            Assert.Null(alerts[otherMode.Id].EvaluatedAt);
            Assert.Equal(date, alerts[above.Id].EvaluatedAt);
            Assert.Equal("Synthetic sample", alerts[above.Id].Source);
            Assert.True(alerts[above.Id].IsStale);
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE", Snapshot(date.AddDays(-2), 90, 100, false), default);
            Assert.Equal(date, (await store.ReadAsync()).Alerts.Single(alert => alert.Id == above.Id).EvaluatedAt);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task DailyChangeWithoutPreviousCloseRemainsUnknown()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            await store.UpdateAsync(state => state with { Alerts = [NewAlert(AlertCondition.DailyChangeBelowPercent, -1)] });
            var date = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
            var page = new MarketPage<EodBar>([Bar(date, 100)], 0, 1, 1);
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE", new(page, "Synthetic sample", date, false), default);
            var alert = Assert.Single((await store.ReadAsync()).Alerts);
            Assert.Null(alert.Triggered);
            Assert.Equal(date, alert.EvaluatedAt);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("USD", "EUR")]
    [InlineData("USD", null)]
    [InlineData(null, "USD")]
    public async Task DailyChangeIsUnknownWhenCurrenciesDifferOrAreMissing(string? latestCurrency, string? previousCurrency)
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            await store.UpdateAsync(state => state with { Alerts = [NewAlert(AlertCondition.DailyChangeAbovePercent, 1)] });
            var date = new DateTimeOffset(2026, 9, 25, 0, 0, 0, TimeSpan.Zero);
            var bars = new[] { Bar(date, 110) with { Currency = latestCurrency }, Bar(date.AddDays(-1), 100) with { Currency = previousCurrency } };
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE",
                new(new(bars, 0, 2, 2), "fixture", date, false), default);
            var alert = Assert.Single((await store.ReadAsync()).Alerts);
            Assert.Null(alert.Triggered);
            Assert.Null(alert.DisplayTriggered);
            Assert.Equal(latestCurrency, alert.LastCurrency);
            Assert.Equal(date, alert.EvaluatedAt);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(null, "USD")]
    [InlineData("USD", null)]
    [InlineData("USD", "EUR")]
    public async Task PriceThresholdIsUnknownWithoutMatchingExpectedCurrency(string? expected, string? reported)
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            var alert = NewAlert(AlertCondition.CloseAbove, 100) with { ExpectedCurrency = expected };
            await store.UpdateAsync(state => state with { Alerts = [alert] });
            var date = new DateTimeOffset(2026, 9, 24, 0, 0, 0, TimeSpan.Zero);
            var bars = new[] { Bar(date, 110) with { Currency = reported } };
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE",
                new(new(bars, 0, 1, 1), "fixture", date, false), default);
            var result = Assert.Single((await store.ReadAsync()).Alerts);
            Assert.Null(result.Triggered);
            Assert.Null(result.DisplayTriggered);
            Assert.Equal(reported, result.LastCurrency);
            Assert.Equal(expected, result.ExpectedCurrency);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void PreviouslySavedAlertDoesNotDisplayUnverifiedResult()
    {
        var old = NewAlert(AlertCondition.DailyChangeAbovePercent, 1) with
        {
            Triggered = true, CurrencyVerified = null
        };
        Assert.Null(old.DisplayTriggered);
    }

    [Fact]
    public async Task EditingAlertPreservesEvaluationAddedByAnotherOperation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            var page = new AlertsPageViewModel(store, new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create());
            await page.RefreshAsync();
            page.Symbol = "DEMO";
            page.Exchange = "SAMPLE";
            page.Threshold = "100";
            page.Currency = "USD";
            await page.SaveCommand.ExecuteAsync();
            var date = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE", Snapshot(date, 110, 100, false), default);
            page.Enabled = false;
            await page.SaveCommand.ExecuteAsync();
            var stored = Assert.Single((await store.ReadAsync()).Alerts);
            Assert.False(stored.Enabled);
            Assert.True(stored.Triggered);
            Assert.Equal(date, stored.EvaluatedAt);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ClosePriceAlertRequiresCurrencyAndChangingItClearsPriorEvaluation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalWorkspaceStore(directory);
            var page = new AlertsPageViewModel(store, new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create());
            await page.RefreshAsync();
            page.Symbol = "DEMO";
            page.Exchange = "SAMPLE";
            page.Threshold = "100";
            await page.SaveCommand.ExecuteAsync();
            Assert.Empty((await store.ReadAsync()).Alerts);
            Assert.Contains("currency", page.Status);
            page.Enabled = false;
            await page.SaveCommand.ExecuteAsync();
            Assert.False(Assert.Single((await store.ReadAsync()).Alerts).Enabled);
            page.Enabled = true;
            await page.SaveCommand.ExecuteAsync();
            Assert.False(Assert.Single((await store.ReadAsync()).Alerts).Enabled);
            page.Currency = "usd";
            await page.SaveCommand.ExecuteAsync();
            var date = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
            await new AlertEvaluator(store).EvaluateAsync(true, "DEMO", "SAMPLE", Snapshot(date, 110, 100, false), default);
            await page.RefreshAsync();
            Assert.True(Assert.Single(page.Alerts).DisplayTriggered);
            page.Currency = "EUR";
            await page.SaveCommand.ExecuteAsync();
            var saved = Assert.Single((await store.ReadAsync()).Alerts);
            Assert.Equal("EUR", saved.ExpectedCurrency);
            Assert.Null(saved.DisplayTriggered);
            Assert.Null(saved.EvaluatedAt);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static PriceAlert NewAlert(AlertCondition condition, decimal threshold) =>
        new(Guid.NewGuid(), "DEMO", "SAMPLE", condition, threshold, true, true, ExpectedCurrency: "USD");

    private static MarketSnapshot<MarketPage<EodBar>> Snapshot(DateTimeOffset date, decimal close, decimal previous, bool stale) =>
        new(new MarketPage<EodBar>([Bar(date, close), Bar(date.AddDays(-1), previous)], 0, 2, 2), "Synthetic sample", date, stale);

    private static EodBar Bar(DateTimeOffset date, decimal close) =>
        new(date, null, null, null, close, null, "DEMO", "USD", "SAMPLE");
}
