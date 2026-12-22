using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class PageViewModelFactory : IPageViewModelFactory
{
    private readonly IReadOnlyDictionary<string, PageViewModel> _pageViewModels;

    public PageViewModelFactory(IEnumerable<PageViewModel> pageViewModels)
    {
        _pageViewModels = pageViewModels.ToDictionary(page => page.Id, StringComparer.Ordinal);
        var catalogIds = PageCatalog.All.Select(page => page.Id).ToHashSet(StringComparer.Ordinal);

        if (!catalogIds.SetEquals(_pageViewModels.Keys))
        {
            throw new InvalidOperationException(
                "Exactly one page ViewModel must be registered for every catalog route.");
        }
    }

    public PageViewModel Create(PageDefinition page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (_pageViewModels.TryGetValue(page.Id, out var pageViewModel))
        {
            return pageViewModel;
        }

        throw new ArgumentException(
            $"No page ViewModel is registered for route '{page.Id}'.",
            nameof(page));
    }
}
