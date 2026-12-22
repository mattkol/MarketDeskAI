using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class SettingsPageViewModelTests
{
    [Fact]
    public async Task LoadAsync_UpdatesSettingsAndState()
    {
        var settingsStore = new TestSettingsStore(new AppSettings
        {
            UseSampleData = false,
            StartupPageId = "watchlists"
        });
        var viewModel = new SettingsPageViewModel(settingsStore);

        await viewModel.LoadAsync();

        Assert.False(viewModel.UseSampleData);
        Assert.Equal("watchlists", viewModel.StartupPageId);
        Assert.Equal(PageContentState.Empty, viewModel.State.State);
        Assert.Equal("Settings loaded", viewModel.State.Title);
    }

    [Fact]
    public async Task SaveAsync_PersistsCurrentSettingsAndReportsSuccess()
    {
        var settingsStore = new TestSettingsStore(new AppSettings());
        var viewModel = new SettingsPageViewModel(settingsStore)
        {
            UseSampleData = false,
            StartupPageId = "compare"
        };

        await viewModel.SaveAsync();

        Assert.Equal(new AppSettings
        {
            UseSampleData = false,
            StartupPageId = "compare"
        }, settingsStore.SavedSettings);
        Assert.Equal("Settings saved", viewModel.State.Title);
    }

}
