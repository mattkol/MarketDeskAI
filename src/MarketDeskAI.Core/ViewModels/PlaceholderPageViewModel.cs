using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public abstract class PlaceholderPageViewModel : PageViewModel
{
    protected PlaceholderPageViewModel(string pageId)
        : base(PageCatalog.All.Single(page => page.Id == pageId))
    {
        State.ShowEmpty(
            "Ready for the next phase",
            $"{Title} is a navigable placeholder. Its market and business features will be added in later phases.");
    }
}
