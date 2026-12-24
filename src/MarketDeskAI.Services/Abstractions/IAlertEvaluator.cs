using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.Abstractions;

public interface IAlertEvaluator
{
    Task EvaluateAsync(bool useSampleData, string symbol, string? exchange,
        MarketSnapshot<MarketPage<EodBar>> snapshot, CancellationToken cancellationToken);
}
