using MarketDeskAI.Services.Models;
using ScottPlot;

namespace MarketDeskAI.Views;

internal sealed record HistoryChartData(
    OHLC[] Candles,
    Bar[] Volumes,
    string PriceAxisLabel,
    string PriceMessage,
    string VolumeMessage)
{
    public static HistoryChartData FromHistory(IReadOnlyList<EodBar> history)
    {
        var candles = new List<OHLC>();
        var volumes = new List<Bar>();
        var currencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingCurrency = false;

        foreach (var row in history.OrderBy(row => row.Date.DateTime))
        {
            var date = row.Date.DateTime;
            if (date.Year < 100) continue;

            if (row.Open is decimal open && row.High is decimal high &&
                row.Low is decimal low && row.Close is decimal close &&
                low <= high && low <= open && low <= close && high >= open && high >= close)
            {
                candles.Add(new OHLC((double)open, (double)high, (double)low, (double)close, date, TimeSpan.FromDays(1)));
                if (string.IsNullOrWhiteSpace(row.Currency)) missingCurrency = true;
                else currencies.Add(row.Currency.Trim());
            }

            if (row.Volume is decimal volume && volume >= 0)
            {
                volumes.Add(new Bar
                {
                    Position = date.ToOADate(),
                    Value = (double)volume,
                    Size = 0.7,
                    FillColor = Color.FromHex("#6C8FB8"),
                    LineWidth = 0
                });
            }
        }

        var currency = currencies.Count == 1 && !missingCurrency ? currencies.Single() : null;
        var priceAxis = currency is null ? "Price" : $"Price ({currency})";
        var priceMessage = DescribeRows(history.Count, candles.Count, "OHLC");
        if (candles.Count > 0 && currency is null)
            priceMessage = Join(priceMessage, "Price currency is missing or varies across these rows.");
        if (candles.GroupBy(candle => candle.DateTime).Any(group => group.Count() > 1))
            priceMessage = Join(priceMessage, "Some price rows share a timestamp and overlap.");

        var volumeMessage = DescribeRows(history.Count, volumes.Count, "volume");
        if (volumes.GroupBy(bar => bar.Position).Any(group => group.Count() > 1))
            volumeMessage = Join(volumeMessage, "Some volume rows share a timestamp and overlap.");

        return new HistoryChartData(candles.ToArray(), volumes.ToArray(), priceAxis, priceMessage, volumeMessage);
    }

    private static string DescribeRows(int total, int shown, string name) =>
        total == 0 ? "No history on this page." :
        shown == 0 ? $"No valid {name} rows to display ({total} omitted)." :
        shown < total ? $"{total - shown} of {total} rows omitted: missing or invalid {name} or date." :
        string.Empty;

    private static string Join(string first, string second) =>
        first.Length == 0 ? second : $"{first} {second}";
}
