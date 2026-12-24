using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Core.ViewModels;

internal sealed record EvaluatedHistory(MarketSnapshot<MarketPage<EodBar>> Snapshot, bool AlertEvaluationFailed);

internal static class EodAlertEvaluation
{
    public static async Task<EvaluatedHistory> EvaluateAsync(IAlertEvaluator? evaluator, bool sample, string symbol, string? exchange,
        MarketSnapshot<MarketPage<EodBar>> snapshot, CancellationToken token)
    {
        if (evaluator is null) return new(snapshot, false);
        try
        {
            await evaluator.EvaluateAsync(sample, symbol, exchange, snapshot, token);
            return new(snapshot, false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(snapshot, true);
        }
    }
}
