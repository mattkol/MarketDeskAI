using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.Abstractions;

public interface IMarketDataClient
{
    Task<MarketPage<Ticker>> SearchAsync(string query, int offset, CancellationToken cancellationToken);
    Task<Ticker> GetTickerAsync(string symbol, CancellationToken cancellationToken);
    Task<MarketPage<EodBar>> GetHistoryAsync(string symbol, string? exchange, DateOnly from, DateOnly to, int offset, CancellationToken cancellationToken);
}
