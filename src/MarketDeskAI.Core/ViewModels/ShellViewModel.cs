using System.Collections.ObjectModel;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Navigation;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class ShellViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IPageViewModelFactory _pageViewModelFactory;
    private readonly SettingsPageViewModel _settingsPage;
    private PageViewModel _currentPage;

    public ShellViewModel(
        INavigationService navigation,
        IPageViewModelFactory pageViewModelFactory,
        SettingsPageViewModel settingsPage)
    {
        _navigation = navigation;
        _pageViewModelFactory = pageViewModelFactory;
        _settingsPage = settingsPage;
        NavigationItems = new ObservableCollection<NavigationItemViewModel>(
            navigation.Pages.Select(page => new NavigationItemViewModel(page)
            {
                IsSelected = page.Id == navigation.CurrentPage.Id
            }));
        _currentPage = pageViewModelFactory.Create(navigation.CurrentPage);
        NavigateCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is string pageId)
                {
                    _navigation.NavigateTo(pageId);
                }
            },
            parameter => parameter is string pageId && navigation.Pages.Any(page => page.Id == pageId));
        navigation.CurrentPageChanged += OnCurrentPageChanged;
    }

    public ObservableCollection<NavigationItemViewModel> NavigationItems { get; }

    public PageViewModel CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public RelayCommand NavigateCommand { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _settingsPage.LoadAsync(cancellationToken);
        _navigation.NavigateTo(_settingsPage.StartupPageId);
    }

    private void OnCurrentPageChanged(PageDefinition page)
    {
        foreach (var item in NavigationItems)
        {
            item.IsSelected = item.Id == page.Id;
        }

        CurrentPage = _pageViewModelFactory.Create(page);
    }
}
