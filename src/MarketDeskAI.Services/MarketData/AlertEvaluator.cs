using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.MarketData;

public sealed class AlertEvaluator(ILocalWorkspaceStore store) : IAlertEvaluator
{
    public async Task EvaluateAsync(bool useSampleData, string symbol, string? exchange,
        MarketSnapshot<MarketPage<EodBar>> snapshot, CancellationToken cancellationToken)
    {
        var bars = snapshot.Data.Items
            .Where(bar => bar.Close.HasValue && string.Equals(bar.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
                (exchange is null || string.Equals(bar.Exchange, exchange, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(bar => bar.Date).ToArray();
        if (bars.Length == 0) return;
        var latest = bars[0];
        var previous = bars.FirstOrDefault(bar => bar.Date.Date < latest.Date.Date);
        await store.UpdateAsync(state => state with
        {
            Alerts = state.Alerts.Select(alert =>
            {
                if (!alert.Enabled || alert.UseSampleData != useSampleData ||
                    !string.Equals(alert.Symbol, symbol, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(alert.Exchange ?? "", exchange ?? "", StringComparison.OrdinalIgnoreCase) ||
                    alert.EvaluatedAt > latest.Date) return alert;
                var close = latest.Close!.Value;
                var matchingPrices = SameCurrency(latest.Currency, previous?.Currency);
                var change = matchingPrices ? DailyChange(close, previous?.Close) : null;
                var matchingThreshold = SameCurrency(latest.Currency, alert.ExpectedCurrency);
                bool? triggered = alert.Condition switch
                {
                    AlertCondition.CloseAbove => matchingThreshold ? close > alert.Threshold : null,
                    AlertCondition.CloseBelow => matchingThreshold ? close < alert.Threshold : null,
                    AlertCondition.DailyChangeAbovePercent => change.HasValue ? change.Value > alert.Threshold : null,
                    AlertCondition.DailyChangeBelowPercent => change.HasValue ? change.Value < alert.Threshold : null,
                    _ => null
                };
                return alert with
                {
                    EvaluatedAt = latest.Date, LastClose = close, Triggered = triggered,
                    Source = snapshot.Source, RetrievedAt = snapshot.RetrievedAt, IsStale = snapshot.IsStale,
                    LastCurrency = latest.Currency,
                    CurrencyVerified = alert.Condition is AlertCondition.CloseAbove or AlertCondition.CloseBelow
                        ? matchingThreshold : matchingPrices
                };
            }).ToArray()
        }, cancellationToken);
    }

    private static bool SameCurrency(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second) &&
        string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase);

    private static decimal? DailyChange(decimal close, decimal? previous)
    {
        if (previous is null or <= 0) return null;
        try { return (close - previous.Value) / previous.Value * 100m; }
        catch (OverflowException) { return null; }
    }
}
