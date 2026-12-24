using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Core.ViewModels;

public sealed record PortfolioQuote(decimal Close, string Currency, DateTimeOffset Date, string Source, DateTimeOffset RetrievedAt, bool IsStale);

public sealed record PortfolioRow(Holding Holding, PortfolioQuote? Quote, decimal? MarketValue, decimal? Gain, decimal? GainPercent)
{
    public string PriceStatus => Quote is null ? "Not loaded" :
        $"{Quote.Currency} {Quote.Close} at {Quote.Date:yyyy-MM-dd} · {Quote.Source} · retrieved {Quote.RetrievedAt:g}" +
        (Quote.IsStale ? " · stale" : "");
}

public sealed record PortfolioCurrencySummary(string Currency, decimal Cost, decimal? MarketValue, decimal? Gain, int Unpriced);

public static class PortfolioValuation
{
    public static PortfolioRow Row(Holding holding, PortfolioQuote? quote)
    {
        var usable = quote is not null && quote.Close > 0 &&
            string.Equals(holding.Currency, quote.Currency, StringComparison.OrdinalIgnoreCase);
        if (!usable) return new(holding, null, null, null, null);
        try
        {
            var cost = holding.Quantity * holding.CostPerUnit;
            var value = holding.Quantity * quote!.Close;
            var gain = value - cost;
            decimal? percent;
            try { percent = cost == 0 ? null : gain / cost * 100m; }
            catch (OverflowException) { percent = null; }
            return new(holding, quote, value, gain, percent);
        }
        catch (OverflowException)
        {
            return new(holding, null, null, null, null);
        }
    }

    public static IReadOnlyList<PortfolioCurrencySummary> Summarize(IEnumerable<PortfolioRow> rows) =>
        rows.GroupBy(row => row.Holding.Currency, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var unpriced = group.Count(row => row.MarketValue is null);
                var cost = group.Sum(row => row.Holding.Quantity * row.Holding.CostPerUnit);
                decimal? value = unpriced == 0 ? group.Sum(row => row.MarketValue!.Value) : null;
                return new PortfolioCurrencySummary(group.Key, cost, value, value - cost, unpriced);
            }).OrderBy(summary => summary.Currency).ToArray();
}
