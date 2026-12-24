using MarketDeskAI.Core.Navigation;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class ShellViewModelTests
{
    [Fact]
    public async Task InitializeAsyncLoadsSavedStartPageAndExposesTwelveRoutes()
    {
        var settingsStore = new TestSettingsStore(
            new AppSettings { StartupPageId = "ticker-search" });
        var settingsPage = new SettingsPageViewModel(settingsStore);
        var navigation = new NavigationService();
        var viewModel = new ShellViewModel(
            navigation,
            PageViewModelFactoryTestData.Create(settingsPage),
            settingsPage);

        await viewModel.InitializeAsync();

        Assert.Equal(12, viewModel.NavigationItems.Count);
        Assert.Equal("ticker-search", viewModel.CurrentPage.Id);
        Assert.IsType<TickerSearchPageViewModel>(viewModel.CurrentPage);
        Assert.Contains(viewModel.NavigationItems, item => item.Id == "ticker-search" && item.IsSelected);
    }

    [Fact]
    public void NavigateCommand_ChangesTheCurrentDedicatedPage()
    {
        var settingsPage = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var navigation = new NavigationService();
        var viewModel = new ShellViewModel(
            navigation,
            PageViewModelFactoryTestData.Create(settingsPage),
            settingsPage);

        viewModel.NavigateCommand.Execute("portfolio");

        Assert.Equal("portfolio", viewModel.CurrentPage.Id);
        Assert.IsType<PortfolioPageViewModel>(viewModel.CurrentPage);
        Assert.Equal(PageContentState.Empty, viewModel.CurrentPage.State.State);
    }
}
