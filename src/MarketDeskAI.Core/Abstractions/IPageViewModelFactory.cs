using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.Abstractions;

public interface IPageViewModelFactory
{
    PageViewModel Create(PageDefinition page);
}
