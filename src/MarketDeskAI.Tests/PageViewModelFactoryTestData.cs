using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Core.Infrastructure.MarketData;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

internal static class PageViewModelFactoryTestData
{
    public static PageViewModelFactory Create(SettingsPageViewModel settingsPage) =>
        new(CreateAll(settingsPage));

    public static PageViewModel[] CreateAll(SettingsPageViewModel? settingsPage = null) =>
    [
        new DashboardPageViewModel(),
        new MarketOverviewPageViewModel(),
        CreateTickerPage(settingsPage),
        new WatchlistsPageViewModel(),
        new PortfolioPageViewModel(),
        new ComparePageViewModel(),
        new AlertsPageViewModel(),
        new NewsEventsPageViewModel(),
        new AiAssistantPageViewModel(),
        new DataSourcesPageViewModel(),
        settingsPage ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings()))
    ];

    private static TickerSearchPageViewModel CreateTickerPage(SettingsPageViewModel? settings)
    {
        var sample = new SampleMarketDataClient();
        var service = new MarketDataService(sample, sample);
        return new TickerSearchPageViewModel(service, settings ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new RequestBudget());
    }
}
