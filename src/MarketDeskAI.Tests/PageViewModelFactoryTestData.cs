using MarketDeskAI.Core.ViewModels;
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
        new TickerSearchPageViewModel(),
        new WatchlistsPageViewModel(),
        new PortfolioPageViewModel(),
        new ComparePageViewModel(),
        new AlertsPageViewModel(),
        new NewsEventsPageViewModel(),
        new AiAssistantPageViewModel(),
        new DataSourcesPageViewModel(),
        settingsPage ?? new SettingsPageViewModel(new TestSettingsStore(new AppSettings()))
    ];
}
