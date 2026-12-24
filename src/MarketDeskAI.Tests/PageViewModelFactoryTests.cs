using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Tests;

public sealed class PageViewModelFactoryTests
{
    [Fact]
    public void Create_ResolvesEveryCatalogRouteToItsDedicatedViewModel()
    {
        var settingsPage = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var factory = PageViewModelFactoryTestData.Create(settingsPage);
        var expectedTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["dashboard"] = typeof(DashboardPageViewModel),
            ["market-overview"] = typeof(MarketOverviewPageViewModel),
            ["ticker-search"] = typeof(TickerSearchPageViewModel),
            ["watchlists"] = typeof(WatchlistsPageViewModel),
            ["portfolio"] = typeof(PortfolioPageViewModel),
            ["compare"] = typeof(ComparePageViewModel),
            ["alerts"] = typeof(AlertsPageViewModel),
            ["reference-data"] = typeof(ReferencePageViewModel),
            ["news"] = typeof(NewsEventsPageViewModel),
            ["assistant"] = typeof(AiAssistantPageViewModel),
            ["data-sources"] = typeof(DataSourcesPageViewModel),
            ["settings"] = typeof(SettingsPageViewModel)
        };

        var resolvedPages = PageCatalog.All.Select(factory.Create).ToArray();

        Assert.Equal(PageCatalog.All.Count, resolvedPages.Length);
        Assert.Equal(PageCatalog.All.Count, resolvedPages.Select(page => page.Id).Distinct().Count());
        foreach (var page in PageCatalog.All)
        {
            var resolved = factory.Create(page);
            Assert.Equal(page.Id, resolved.Id);
            Assert.Equal(expectedTypes[page.Id], resolved.GetType());
        }

        Assert.Same(settingsPage, factory.Create(PageCatalog.All.Single(page => page.Id == "settings")));
    }

    [Fact]
    public void Constructor_RejectsMissingCatalogRouteViewModel()
    {
        var pageViewModels = PageViewModelFactoryTestData.CreateAll()
            .Where(page => page.Id != "alerts");

        Assert.Throws<InvalidOperationException>(() => new PageViewModelFactory(pageViewModels));
    }
}
