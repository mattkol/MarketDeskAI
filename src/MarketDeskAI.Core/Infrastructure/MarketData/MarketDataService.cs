using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Core.Infrastructure.MarketData;

public sealed class MarketDataService(IMarketDataClient live, SampleMarketDataClient sample, string? cacheDirectory = null)
{
    private readonly string _cacheDirectory = cacheDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarketDeskAI", "MarketCache");

    public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) =>
        GetAsync(useSample, $"search|{query.Trim().ToUpperInvariant()}|{offset}", refresh,
            client => client.SearchAsync(query, offset, token), token);

    public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
        GetAsync(useSample, $"ticker|{symbol.Trim().ToUpperInvariant()}", refresh,
            client => client.GetTickerAsync(symbol, token), token);

    public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (from > to || from < today.AddYears(-1) || to > today)
            throw new ArgumentException("Choose a date range within the last year.");
        return GetAsync(useSample, $"history|{symbol.Trim().ToUpperInvariant()}|{exchange?.Trim().ToUpperInvariant()}|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}|{offset}", refresh,
            client => client.GetHistoryAsync(symbol, exchange, from, to, offset, token), token);
    }

    private async Task<MarketSnapshot<T>> GetAsync<T>(bool useSample, string cacheKey, bool refresh, Func<IMarketDataClient, Task<T>> fetch, CancellationToken token)
    {
        var source = useSample ? "Synthetic sample" : "Marketstack v2";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{cacheKey}")));
        var path = Path.Combine(_cacheDirectory, $"{hash}.json");
        if (!refresh && File.Exists(path))
        {
            await using var stream = File.OpenRead(path);
            var cached = await JsonSerializer.DeserializeAsync<CacheEntry<T>>(stream, cancellationToken: token)
                ?? throw new InvalidDataException("A market data cache entry is invalid.");
            if (cached.Data is null || cached.RetrievedAt == default)
                throw new InvalidDataException("A market data cache entry is invalid.");
            return new(cached.Data, source, cached.RetrievedAt, DateTimeOffset.UtcNow - cached.RetrievedAt > TimeSpan.FromHours(24));
        }

        var data = await fetch(useSample ? sample : live);
        var now = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(_cacheDirectory);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(stream, new CacheEntry<T>(data, now), cancellationToken: token);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new(data, source, now, false);
    }

    private sealed record CacheEntry<T>(T Data, DateTimeOffset RetrievedAt);
}
