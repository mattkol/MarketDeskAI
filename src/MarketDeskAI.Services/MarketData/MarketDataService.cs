using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Services.MarketData;

public sealed class MarketDataService(IMarketDataClient live, SampleMarketDataClient sample, string? cacheDirectory = null, TimeProvider? clock = null) : IMarketDataService, IReferenceDataService
{
    private readonly string _cacheDirectory = cacheDirectory ?? Path.Combine(
        MarketDatabase.DefaultDirectory, "MarketCache");
    private readonly MarketDatabase _database = new(MarketDatabase.DatabasePath(
        cacheDirectory is null ? MarketDatabase.DefaultDirectory : Path.GetFullPath(cacheDirectory)));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<MarketSnapshot<MarketPage<MarketReference>>?> GetCachedReferenceAsync(ReferenceCategory category, int offset, CancellationToken token)
    {
        var result = await ReadCachedAsync<MarketPage<MarketReference>>(false, ReferenceCacheKey(category, offset), token);
        if (result is not null) ValidateReferencePage(result.Data, offset);
        return result;
    }

    public async Task<MarketSnapshot<MarketPage<MarketReference>>> GetReferenceAsync(ReferenceCategory category, int offset, bool refresh, CancellationToken token)
    {
        var result = await GetAsync(false, ReferenceCacheKey(category, offset), refresh,
            client => client is IReferenceDataClient references
                ? references.GetReferenceAsync(category, offset, token)
                : throw new InvalidOperationException("The selected provider does not support reference data."), token);
        ValidateReferencePage(result.Data, offset);
        return result;
    }

    private static string ReferenceCacheKey(ReferenceCategory category, int offset)
    {
        if (!Enum.IsDefined(category)) throw new ArgumentOutOfRangeException(nameof(category));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        return $"reference|{category}|{offset}";
    }

    private static void ValidateReferencePage(MarketPage<MarketReference> page, int offset)
    {
        if (page.Items is null || page.Offset != offset || page.Count < 0 || page.Count != page.Items.Count ||
            page.Total < 0 || page.Offset + (long)page.Count > page.Total ||
            (page.Count == 0 && page.Offset < page.Total) ||
            page.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.Code) || item.Name is null || item.Details is null))
            throw new InvalidDataException("A cached reference page is invalid.");
    }

    public async Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token)
    {
        var result = await ReadCachedAsync<MarketPage<Ticker>>(useSample, SearchCacheKey("", 0), token);
        if (result is not null)
        {
            var page = result.Data;
            if (page.Items is null || page.Offset != 0 || page.Count < 0 || page.Total < page.Count ||
                page.Items.Count != page.Count || page.Items.Any(ticker => ticker is null || string.IsNullOrWhiteSpace(ticker.Symbol)))
                throw new InvalidDataException("The cached symbol catalog is invalid.");
        }
        return result;
    }

    public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) =>
        GetAsync(useSample, SearchCacheKey(query, offset), refresh,
            client => client.SearchAsync(query, offset, token), token);

    private static string SearchCacheKey(string query, int offset) => $"search|{query.Trim().ToUpperInvariant()}|{offset}";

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
        if (!refresh)
        {
            var cached = await ReadCachedAsync<T>(useSample, cacheKey, token);
            if (cached is not null) return cached;
        }

        var data = await fetch(useSample ? sample : live);
        token.ThrowIfCancellationRequested();
        var now = _clock.GetUtcNow();
        var entry = new CacheEntry<T>(data, now);
        Validate(entry);
        await _database.ExecuteAsync((connection, transaction, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(connection, transaction, source, cacheKey, entry, replace: true);
            return true;
        }, token);
        return new(data, source, now, false);
    }

    private async Task<MarketSnapshot<T>?> ReadCachedAsync<T>(bool useSample, string cacheKey, CancellationToken token)
    {
        var source = useSample ? "Synthetic sample" : "Marketstack v2";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{cacheKey}")));
        var path = Path.Combine(_cacheDirectory, $"{hash}.json");
        var cached = await _database.ExecuteAsync((connection, transaction, cancellationToken) =>
        {
            var existing = Read<T>(connection, transaction, source, cacheKey);
            if (existing is not null) return existing;
            cancellationToken.ThrowIfCancellationRequested();
            FileStream stream;
            try { stream = File.OpenRead(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            using (stream)
            {
                var legacy = JsonSerializer.Deserialize<CacheEntry<T>>(stream);
                Validate(legacy);
                cancellationToken.ThrowIfCancellationRequested();
                Write(connection, transaction, source, cacheKey, legacy!, replace: false);
                return Read<T>(connection, transaction, source, cacheKey);
            }
        }, token);
        return cached is null ? null :
            new(cached.Data, source, cached.RetrievedAt, _clock.GetUtcNow() - cached.RetrievedAt > TimeSpan.FromHours(24));
    }

    private static CacheEntry<T>? Read<T>(SqliteConnection connection, SqliteTransaction transaction, string source, string cacheKey)
    {
        using var command = MarketDatabase.Command(connection, transaction,
            "SELECT payload, retrieved_at FROM cache_entries WHERE source = $source AND cache_key = $key;");
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$key", cacheKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        if (reader.GetFieldType(0) != typeof(string) || reader.GetFieldType(1) != typeof(string) ||
            !DateTimeOffset.TryParseExact(reader.GetString(1), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var retrievedAt))
            throw new InvalidDataException("A market data cache entry is invalid.");
        var entry = new CacheEntry<T>(JsonSerializer.Deserialize<T>(reader.GetString(0))!, retrievedAt);
        Validate(entry);
        return entry;
    }

    private static void Write<T>(SqliteConnection connection, SqliteTransaction transaction, string source, string cacheKey, CacheEntry<T> entry, bool replace)
    {
        var conflict = replace
            ? "DO UPDATE SET payload = excluded.payload, retrieved_at = excluded.retrieved_at WHERE excluded.retrieved_at >= cache_entries.retrieved_at"
            : "DO NOTHING";
        using var command = MarketDatabase.Command(connection, transaction,
            $"INSERT INTO cache_entries (source, cache_key, payload, retrieved_at) VALUES ($source, $key, $payload, $retrieved) ON CONFLICT(source, cache_key) {conflict};");
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$key", cacheKey);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(entry.Data));
        command.Parameters.AddWithValue("$retrieved", entry.RetrievedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private static void Validate<T>(CacheEntry<T>? entry)
    {
        if (entry is null || entry.Data is null || entry.RetrievedAt == default)
            throw new InvalidDataException("A market data cache entry is invalid.");
    }

    private sealed record CacheEntry<T>(T Data, DateTimeOffset RetrievedAt);
}
