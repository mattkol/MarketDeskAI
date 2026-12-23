namespace MarketDeskAI.Services.Abstractions;

public interface IRequestBudget
{
    int Limit { get; }
    Task<int> GetUsedAsync(CancellationToken cancellationToken = default);
}
