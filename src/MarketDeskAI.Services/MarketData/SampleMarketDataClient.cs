using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.MarketData;

public sealed class SampleMarketDataClient : IMarketDataClient
{
    private static readonly Ticker[] Tickers =
    [
        new("DEMO", "Demo Industries (synthetic)", "SAMPLE"),
        new("EXAMPLE", "Example Holdings (synthetic)", "SAMPLE")
    ];

    public Task<MarketPage<Ticker>> SearchAsync(string query, int offset, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        var term = query.Trim();
        var matches = Tickers.Where(t => t.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || t.Symbol.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        var items = matches.Skip(offset).Take(100).ToArray();
        return Task.FromResult(new MarketPage<Ticker>(items, offset, items.Length, matches.Length));
    }

    public Task<Ticker> GetTickerAsync(string symbol, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Tickers.FirstOrDefault(t => t.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase))
            ?? throw new MarketDataException(MarketDataError.Provider, "The synthetic ticker was not found."));
    }

    public Task<MarketPage<EodBar>> GetHistoryAsync(string symbol, string? exchange, DateOnly from, DateOnly to, int offset, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Tickers.Any(t => t.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)))
            throw new MarketDataException(MarketDataError.Provider, "The synthetic ticker was not found.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (from > to || from < today.AddYears(-1) || to > today)
            throw new ArgumentException("Choose a date range within the last year.");
        var items = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .Select(i => from.AddDays(i))
            .Where(d => d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            .Reverse()
            .Select(d =>
            {
                var price = 100m + (d.DayNumber % 35);
                return new EodBar(new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), price, price + 2, price - 2, price + 1, 100000 + (d.DayNumber % 1000), symbol.ToUpperInvariant(), "USD", "SAMPLE");
            }).ToArray();
        var page = items.Skip(offset).Take(100).ToArray();
        return Task.FromResult(new MarketPage<EodBar>(page, offset, page.Length, items.Length));
    }
}
