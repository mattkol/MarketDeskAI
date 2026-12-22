using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class NavigationItemViewModel(PageDefinition definition) : ObservableObject
{
    private bool _isSelected;

    public string Id => definition.Id;

    public string Title => definition.Title;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
