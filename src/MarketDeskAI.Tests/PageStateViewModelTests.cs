using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Tests;

public sealed class PageStateViewModelTests
{
    [Fact]
    public void ShowLoading_ExposesLoadingStateAndMessage()
    {
        var state = new PageStateViewModel();

        state.ShowLoading("Fetching sample data...");

        Assert.Equal(PageContentState.Loading, state.State);
        Assert.True(state.IsLoading);
        Assert.Equal("Fetching sample data...", state.Message);
    }

    [Fact]
    public void ShowError_ExposesErrorStateAndMessage()
    {
        var state = new PageStateViewModel();

        state.ShowError("Storage is unavailable.");

        Assert.Equal(PageContentState.Error, state.State);
        Assert.False(state.IsLoading);
        Assert.Equal("Storage is unavailable.", state.Message);
    }
}
