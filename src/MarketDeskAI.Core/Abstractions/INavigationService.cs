using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.Abstractions;

public interface INavigationService
{
    IReadOnlyList<PageDefinition> Pages { get; }

    PageDefinition CurrentPage { get; }

    event Action<PageDefinition>? CurrentPageChanged;

    bool NavigateTo(string pageId);
}
