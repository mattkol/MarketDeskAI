using System.Globalization;
using System.Text;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Core.ViewModels;

public sealed record ComparisonInput(string Symbol, string? Exchange, MarketSnapshot<MarketPage<EodBar>> Snapshot)
{
    public IReadOnlyList<MarketSnapshot<MarketPage<EodBar>>> AdditionalPages { get; init; } = [];
    public IEnumerable<MarketSnapshot<MarketPage<EodBar>>> Pages => new[] { Snapshot }.Concat(AdditionalPages);
    public MarketSnapshot<MarketPage<EodBar>> LastPage => AdditionalPages.Count == 0 ? Snapshot : AdditionalPages[^1];
}
public sealed record ComparisonPoint(DateOnly Date, decimal Close, decimal Normalized, decimal? Volume,
    string? Currency, string Source, DateTimeOffset RetrievedAt, bool IsStale);
public sealed class ComparisonCurrencyException(string symbol, string? exchange, string earlierCurrency, DateOnly earlierDate,
    string latestCurrency, DateOnly latestDate, DateOnly suggestedFrom)
    : Exception($"Cannot compare {symbol}@{exchange}: {earlierCurrency} on {earlierDate:yyyy-MM-dd} and {latestCurrency} on {latestDate:yyyy-MM-dd}. " +
        $"To exclude earlier reported currencies for this listing in the loaded data, use a start date of {suggestedFrom:yyyy-MM-dd} or later. A new comparison may use requests.")
{
    public DateOnly SuggestedFrom { get; } = suggestedFrom;
}
public sealed record ComparisonSeries(string Symbol, string? Exchange, string? Currency, bool HasUnknownCurrency,
    string Source, DateTimeOffset RetrievedAt, bool IsStale, bool HasNext, IReadOnlyList<ComparisonPoint> Points, int MissingDates)
{
    public string CurrencyDisplay => Currency is null ? "Unknown" : HasUnknownCurrency ? $"{Currency} / unknown" : Currency;
    public string CurrencyStatus => HasUnknownCurrency
        ? "Currency consistency unverified; normalized changes assume unchanged currency"
        : "Reported currency consistent";
    public decimal StartClose => Points[0].Close;
    public decimal EndClose => Points[^1].Close;
    public decimal ChangePercent => Points[^1].Normalized - 100m;
    public decimal? AverageVolume => Points.Any(point => point.Volume.HasValue)
        ? Points.Where(point => point.Volume.HasValue).Average(point => point.Volume!.Value) : null;
}

public static class ComparisonData
{
    public static IReadOnlyList<ComparisonSeries> Align(IReadOnlyList<ComparisonInput> inputs)
    {
        if (inputs.Count == 0) return [];
        var series = inputs.Select(input =>
        {
            var pages = input.Pages.ToArray();
            var datesSeen = new HashSet<DateOnly>();
            foreach (var page in pages)
            {
                var dates = page.Data.Items.Select(bar => DateOnly.FromDateTime(bar.Date.Date)).Distinct().ToArray();
                if (dates.Any(date => !datesSeen.Add(date)))
                    throw new InvalidDataException("History pages overlap. Reload the comparison to avoid missing data.");
            }
            return pages.SelectMany(page => page.Data.Items.Select(bar => (Bar: bar, Snapshot: page)))
                .Where(item => item.Bar.Close > 0 && string.Equals(item.Bar.Symbol, input.Symbol, StringComparison.OrdinalIgnoreCase) &&
                    (input.Exchange is null || string.Equals(item.Bar.Exchange, input.Exchange, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(item => DateOnly.FromDateTime(item.Bar.Date.Date))
                .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.Bar.Date).First());
        }).ToArray();
        var allDates = series.SelectMany(bars => bars.Keys).Distinct().ToArray();
        var dates = series[0].Keys.Where(date => series.All(bars => bars.ContainsKey(date))).Order().ToArray();
        if (dates.Length == 0) return [];
        return inputs.Select((input, index) =>
        {
            var bars = series[index];
            var currencies = bars.Values.Select(item => NormalizeCurrency(item.Bar.Currency)).ToArray();
            var knownCurrencies = currencies.Where(currency => currency is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (knownCurrencies.Length > 1)
            {
                var known = bars.OrderBy(item => item.Key)
                    .Select(item => (Date: item.Key, Currency: NormalizeCurrency(item.Value.Bar.Currency)))
                    .Where(item => item.Currency is not null).ToArray();
                var latest = known[^1];
                var earlier = known.Last(item => !string.Equals(item.Currency, latest.Currency, StringComparison.OrdinalIgnoreCase));
                var suggestedFrom = known.First(item => item.Date > earlier.Date).Date;
                throw new ComparisonCurrencyException(input.Symbol, input.Exchange, earlier.Currency!, earlier.Date,
                    latest.Currency!, latest.Date, suggestedFrom);
            }
            var first = bars[dates[0]].Bar.Close!.Value;
            var points = dates.Select(date => new ComparisonPoint(date, bars[date].Bar.Close!.Value,
                bars[date].Bar.Close!.Value / first * 100m, bars[date].Bar.Volume,
                NormalizeCurrency(bars[date].Bar.Currency), bars[date].Snapshot.Source, bars[date].Snapshot.RetrievedAt, bars[date].Snapshot.IsStale)).ToArray();
            return new ComparisonSeries(input.Symbol, input.Exchange, knownCurrencies.SingleOrDefault(),
                currencies.Any(currency => currency is null), input.Snapshot.Source,
                input.Pages.Min(page => page.RetrievedAt), input.Pages.Any(page => page.IsStale),
                input.LastPage.Data.HasNext, points, allDates.Count(date => !bars.ContainsKey(date)));
        }).ToArray();
    }

    public static string ToCsv(IEnumerable<ComparisonSeries> series)
    {
        var items = series.ToArray();
        var coverage = items.Any(item => item.HasNext) ? "Partial: more pages available" : "All reported pages loaded";
        var output = new StringBuilder("Symbol,Exchange,Date,Close,Currency,Normalized index (start=100),Volume (reported units),Source,Retrieved UTC,Stale,Comparison coverage,Listing has more pages,Currency consistency\r\n");
        foreach (var item in items)
            foreach (var point in item.Points)
                output.AppendJoin(',', CsvCell(item.Symbol), CsvCell(item.Exchange ?? ""), point.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    point.Close.ToString(CultureInfo.InvariantCulture), CsvCell(point.Currency ?? ""), point.Normalized.ToString(CultureInfo.InvariantCulture),
                    point.Volume?.ToString(CultureInfo.InvariantCulture) ?? "", CsvCell(point.Source),
                    point.RetrievedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), point.IsStale ? "true" : "false",
                    CsvCell(coverage), item.HasNext ? "true" : "false", CsvCell(item.CurrencyStatus)).Append("\r\n");
        return output.ToString();
    }

    private static string? NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? null : currency.Trim();

    internal static string CsvCell(string value)
    {
        var trimmed = value.TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n' ||
            trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
