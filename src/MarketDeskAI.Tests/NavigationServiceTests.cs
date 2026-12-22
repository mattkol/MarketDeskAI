using MarketDeskAI.Core.Navigation;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Tests;

public sealed class NavigationServiceTests
{
    [Fact]
    public void Constructor_FallsBackToDashboardWhenSavedPageIsUnknown()
    {
        var navigation = new NavigationService(new AppSettings { StartupPageId = "removed-page" });

        Assert.Equal("dashboard", navigation.CurrentPage.Id);
    }

    [Fact]
    public void NavigateTo_KnownPageChangesCurrentPageAndRaisesEvent()
    {
        var navigation = new NavigationService();
        PageDefinition? changedPage = null;
        navigation.CurrentPageChanged += page => changedPage = page;

        var navigated = navigation.NavigateTo("portfolio");

        Assert.True(navigated);
        Assert.Equal("portfolio", navigation.CurrentPage.Id);
        Assert.Equal("portfolio", changedPage?.Id);
    }

    [Fact]
    public void NavigateTo_UnknownPageDoesNotChangeCurrentPage()
    {
        var navigation = new NavigationService();

        var navigated = navigation.NavigateTo("not-a-page");

        Assert.False(navigated);
        Assert.Equal("dashboard", navigation.CurrentPage.Id);
    }
}
