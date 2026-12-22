using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.Navigation;

public sealed class NavigationService : INavigationService
{
    private readonly IReadOnlyList<PageDefinition> _pages;

    public NavigationService(AppSettings? settings = null, IReadOnlyList<PageDefinition>? pages = null)
    {
        _pages = pages ?? PageCatalog.All;
        if (_pages.Count == 0)
        {
            throw new ArgumentException("At least one page must be registered.", nameof(pages));
        }

        var requestedPage = settings?.StartupPageId ?? AppSettings.DefaultStartupPageId;
        CurrentPage = _pages.FirstOrDefault(page => page.Id == requestedPage) ?? _pages[0];
    }

    public IReadOnlyList<PageDefinition> Pages => _pages;

    public PageDefinition CurrentPage { get; private set; }

    public event Action<PageDefinition>? CurrentPageChanged;

    public bool NavigateTo(string pageId)
    {
        var page = _pages.FirstOrDefault(candidate => candidate.Id == pageId);
        if (page is null)
        {
            return false;
        }

        if (page != CurrentPage)
        {
            CurrentPage = page;
            CurrentPageChanged?.Invoke(page);
        }

        return true;
    }
}
