using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.MarketData;

public sealed class MarketstackClient(HttpClient httpClient, ICredentialStore credentials, RequestBudget budget) : IMarketDataClient, IReferenceDataClient
{
    public const string CredentialName = MarketstackCredential.Name;
    private const int PageSize = 100;

    public async Task<MarketPage<Ticker>> SearchAsync(string query, int offset, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateOffset(offset);
        var term = query.Trim();
        var filter = term.Length == 0 ? "" : $"search={Uri.EscapeDataString(term)}&";
        using var json = await GetAsync($"tickerslist?{filter}limit={PageSize}&offset={offset}", cancellationToken);
        return ReadPage(json.RootElement, offset, ReadSearchTicker, "ticker records");
    }

    public async Task<MarketPage<MarketReference>> GetReferenceAsync(ReferenceCategory category, int offset, CancellationToken token)
    {
        ValidateOffset(offset);
        var endpoint = category switch
        {
            ReferenceCategory.Exchanges => "exchanges",
            ReferenceCategory.Currencies => "currencies",
            ReferenceCategory.Timezones => "timezones",
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
        using var json = await GetAsync($"{endpoint}?limit={PageSize}&offset={offset}", token);
        return ReadPage(json.RootElement, offset, row => ReadReference(row, category), "reference records");
    }

    private static MarketReference ReadReference(JsonElement row, ReferenceCategory category)
    {
        string? Read(string name) => ReadSearchString(row, name, $"reference {name}");
        string Required(string name) => Read(name) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new FormatException();
        string Details(params (string Label, string? Value)[] values) =>
            string.Join("; ", values.Where(value => !string.IsNullOrWhiteSpace(value.Value))
                .Select(value => $"{value.Label}: {value.Value}"));
        return category switch
        {
            ReferenceCategory.Exchanges => new(Required("mic"), Read("name") ?? "Name unavailable",
                Details(("Acronym", Read("acronym")), ("Country", Read("country")), ("Country code", Read("country_code")),
                    ("City", Read("city")), ("Website", Read("website")))),
            ReferenceCategory.Currencies => new(Required("code"), Read("name") ?? "Name unavailable",
                Details(("Symbol", Read("symbol")), ("Native symbol", Read("symbol_native")))),
            ReferenceCategory.Timezones => new(Required("timezone"), Read("abbr") ?? "Abbreviation unavailable",
                Details(("Daylight abbreviation", Read("abbr_dst")))),
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
    }

    public async Task<Ticker> GetTickerAsync(string symbol, CancellationToken cancellationToken)
    {
        ValidateSymbol(symbol);
        using var json = await GetAsync($"tickers/{Uri.EscapeDataString(symbol.Trim().ToUpperInvariant())}", cancellationToken);
        try { return ReadTicker(json.RootElement, "symbol"); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
        { throw InvalidResponse("ticker details"); }
    }

    public async Task<MarketPage<EodBar>> GetHistoryAsync(string symbol, string? exchange, DateOnly from, DateOnly to, int offset, CancellationToken cancellationToken)
    {
        ValidateSymbol(symbol);
        if (string.IsNullOrWhiteSpace(exchange))
            throw new ArgumentException("The selected listing has no exchange MIC; its history cannot be safely distinguished.");
        ValidateOffset(offset);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (from > to || from < today.AddYears(-1) || to > today)
            throw new ArgumentException("Choose a date range within the last year.");
        var normalizedSymbol = symbol.Trim().ToUpperInvariant();
        var normalizedExchange = exchange.Trim().ToUpperInvariant();
        using var json = await GetAsync($"eod?symbols={Uri.EscapeDataString(normalizedSymbol)}&exchange={Uri.EscapeDataString(normalizedExchange)}&date_from={from:yyyy-MM-dd}&date_to={to:yyyy-MM-dd}&limit={PageSize}&offset={offset}", cancellationToken);
        return ReadPage(json.RootElement, offset, row =>
        {
            var bar = ReadBar(row);
            var tradingDate = DateOnly.FromDateTime(bar.Date.DateTime);
            if (!string.Equals(bar.Symbol, normalizedSymbol, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(bar.Exchange, normalizedExchange, StringComparison.OrdinalIgnoreCase) ||
                tradingDate < from || tradingDate > to)
                throw new FormatException();
            return bar;
        }, "history records");
    }

    private async Task<JsonDocument> GetAsync(string query, CancellationToken cancellationToken)
    {
        var key = await credentials.GetAsync(CredentialName, cancellationToken);
        if (string.IsNullOrWhiteSpace(key))
            throw new MarketDataException(MarketDataError.MissingCredential, "Add a Marketstack key in Settings before requesting live data.");
        await budget.ReserveAsync(cancellationToken);
        try
        {
            var separator = query.Contains('?') ? "&" : "?";
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.marketstack.com/v2/{query}{separator}access_key={Uri.EscapeDataString(key)}");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            JsonDocument? document = null;
            try { document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken); }
            catch (JsonException)
            {
                if (response.IsSuccessStatusCode) throw InvalidResponse("JSON");
            }
            if (!response.IsSuccessStatusCode || HasError(document))
            {
                var error = Classify(response.StatusCode, document);
                document?.Dispose();
                throw error;
            }
            return document ?? throw InvalidResponse("JSON");
        }
        catch (HttpRequestException)
        {
            throw new MarketDataException(MarketDataError.Network, "Marketstack could not be reached. Cached data is still available.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MarketDataException(MarketDataError.Network, "The Marketstack request timed out. Retry manually later.");
        }
    }

    private static bool HasError(JsonDocument? document) =>
        document?.RootElement.ValueKind == JsonValueKind.Object &&
        document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object;

    private static MarketDataException Classify(HttpStatusCode status, JsonDocument? document)
    {
        var type = "";
        var code = 0;
        if (HasError(document))
        {
            var error = document!.RootElement.GetProperty("error");
            if (error.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String) type = t.GetString() ?? "";
            if (error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number) c.TryGetInt32(out code);
        }
        if (code == 104 || type.Contains("usage_limit", StringComparison.OrdinalIgnoreCase) || type.Contains("quota", StringComparison.OrdinalIgnoreCase))
            return new(MarketDataError.QuotaExhausted, "Marketstack reports that the account quota is exhausted.");
        if (status == HttpStatusCode.TooManyRequests || type.Contains("rate_limit", StringComparison.OrdinalIgnoreCase))
            return new(MarketDataError.RateLimit, "Marketstack rate limit reached. Retry manually later.");
        if (status == HttpStatusCode.Unauthorized || code is 101 or 102 || type.Contains("access_key", StringComparison.OrdinalIgnoreCase))
            return new(MarketDataError.InvalidCredential, "Marketstack rejected the API key.");
        if (status == HttpStatusCode.Forbidden || code is 103 or 105 || type.Contains("plan", StringComparison.OrdinalIgnoreCase))
            return new(MarketDataError.PlanRestriction, "This request is not available on the current Marketstack plan.");
        return new(MarketDataError.Provider, "Marketstack could not complete the request. Check the request and provider status.");
    }

    private static MarketPage<T> ReadPage<T>(JsonElement root, int requestedOffset, Func<JsonElement, T> map, string recordDescription)
    {
        var responsePart = "pagination fields";
        try
        {
            var pagination = root.GetProperty("pagination");
            var offset = pagination.GetProperty("offset").GetInt32();
            var count = pagination.GetProperty("count").GetInt32();
            var total = pagination.GetProperty("total").GetInt32();
            responsePart = recordDescription;
            var items = root.GetProperty("data").EnumerateArray().Select(map).ToArray();
            if (offset != requestedOffset || count < 0 || count > PageSize || total < 0 || count != items.Length ||
                offset + (long)count > total || (count == 0 && offset < total))
                throw InvalidResponse("pagination counts");
            return new(items, offset, count, total);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        { throw InvalidResponse(responsePart); }
    }

    private static Ticker ReadSearchTicker(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object)
            throw InvalidResponse("ticker record shape");
        var symbol = ReadSearchString(row, "ticker", "ticker symbol");
        if (string.IsNullOrWhiteSpace(symbol))
            throw InvalidResponse("ticker symbol");
        var name = ReadSearchString(row, "name", "ticker name");
        string? exchange = null;
        if (row.TryGetProperty("stock_exchange", out var e) && e.ValueKind == JsonValueKind.Object)
            exchange = ReadSearchString(e, "mic", "ticker exchange MIC");
        return new(symbol, string.IsNullOrWhiteSpace(name) ? "Name unavailable" : name, exchange,
            ReadSearchString(row, "sector", "ticker sector"),
            ReadSearchString(row, "industry", "ticker industry"));
    }

    private static string? ReadSearchString(JsonElement row, string property, string description)
    {
        if (!row.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw InvalidResponse(description);
        return value.GetString();
    }

    private static Ticker ReadTicker(JsonElement row, string symbolProperty)
    {
        var symbol = RequiredString(row, symbolProperty);
        var name = RequiredString(row, "name");
        string? exchange = null;
        if (row.TryGetProperty("stock_exchange", out var e) && e.ValueKind == JsonValueKind.Object)
            exchange = OptionalString(e, "mic");
        return new(symbol, name, exchange, OptionalString(row, "sector"), OptionalString(row, "industry"));
    }

    private static EodBar ReadBar(JsonElement row)
    {
        var dateText = RequiredString(row, "date");
        if (!DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new FormatException();
        return new(date, OptionalDecimal(row, "open"), OptionalDecimal(row, "high"), OptionalDecimal(row, "low"),
            OptionalDecimal(row, "close"), OptionalDecimal(row, "volume"), RequiredString(row, "symbol"), OptionalString(row, "price_currency"), RequiredString(row, "exchange"));
    }

    private static string RequiredString(JsonElement row, string property) =>
        OptionalString(row, property) is { Length: > 0 } value ? value : throw new FormatException();
    private static string? OptionalString(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;
    private static decimal? OptionalDecimal(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetDecimal() : null;
    private static MarketDataException InvalidResponse(string responsePart) =>
        new(MarketDataError.InvalidResponse, $"Marketstack returned an invalid response ({responsePart}).");
    private static void ValidateOffset(int offset) { if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset)); }
    private static void ValidateSymbol(string symbol) { ArgumentException.ThrowIfNullOrWhiteSpace(symbol); }
}
