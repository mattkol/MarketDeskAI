using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public abstract class PageViewModel(PageDefinition definition) : ObservableObject
{
    public string Id => definition.Id;

    public string Title => definition.Title;

    public string Description => definition.Description;

    public PageStateViewModel State { get; } = new();
}
