using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

internal static class PageViewModelFactoryTestData
{
    public static PageViewModelFactory Create(SettingsPageViewModel settingsPage) =>
        new(CreateAll(settingsPage));

    public static PageViewModel[] CreateAll(SettingsPageViewModel? settingsPage = null) =>
    [
        new DashboardPageViewModel(new LocalWorkspaceStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))), TestTaskRunner.Create()),
        new MarketOverviewPageViewModel(),
        CreateTickerPage(settingsPage),
        new WatchlistsPageViewModel(new LocalWorkspaceStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))), TestTaskRunner.Create()),
        CreatePortfolioPage(settingsPage),
        CreateComparePage(settingsPage),
        new AlertsPageViewModel(new LocalWorkspaceStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))),
            settingsPage ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create()),
        CreateReferencePage(settingsPage),
        new NewsEventsPageViewModel(),
        new AiAssistantPageViewModel(),
        new DataSourcesPageViewModel(),
        settingsPage ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings()))
    ];

    private static TickerSearchPageViewModel CreateTickerPage(SettingsPageViewModel? settings)
    {
        var sample = new SampleMarketDataClient();
        var service = new MarketDataService(sample, sample, TemporaryPath());
        return new TickerSearchPageViewModel(service, settings ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())),
            new RequestBudget(TemporaryPath()), TestTaskRunner.Create());
    }

    private static PortfolioPageViewModel CreatePortfolioPage(SettingsPageViewModel? settings)
    {
        var sample = new SampleMarketDataClient();
        return new PortfolioPageViewModel(new LocalWorkspaceStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))),
            new MarketDataService(sample, sample, TemporaryPath()), settings ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create());
    }

    private static ComparePageViewModel CreateComparePage(SettingsPageViewModel? settings)
    {
        var sample = new SampleMarketDataClient();
        var store = new LocalWorkspaceStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        return new ComparePageViewModel(new MarketDataService(sample, sample, TemporaryPath()),
            settings ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create(),
            new TestCsvPicker(), new AlertEvaluator(store));
    }

    private sealed class TestCsvPicker : MarketDeskAI.Core.Abstractions.ISaveCsvPicker
    {
        public string? PickPath() => null;
    }

    private static ReferencePageViewModel CreateReferencePage(SettingsPageViewModel? settings)
    {
        var sample = new SampleMarketDataClient();
        return new ReferencePageViewModel(new MarketDataService(sample, sample, TemporaryPath()),
            settings ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), TestTaskRunner.Create());
    }

    private static string TemporaryPath() => Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
}
