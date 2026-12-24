using System.Globalization;
using System.Text;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Core.ViewModels;

public static class HistoryCsv
{
    public static string Create(MarketSnapshot<MarketPage<EodBar>> snapshot)
    {
        var text = new StringBuilder("DateTime,Symbol,Exchange,Open,High,Low,Close,Price currency,Volume (reported units),Source,Retrieved UTC,Stale\r\n");
        foreach (var bar in snapshot.Data.Items)
            text.AppendJoin(',', bar.Date.ToString("O", CultureInfo.InvariantCulture), ComparisonData.CsvCell(bar.Symbol),
                ComparisonData.CsvCell(bar.Exchange ?? ""), Number(bar.Open), Number(bar.High), Number(bar.Low), Number(bar.Close),
                ComparisonData.CsvCell(bar.Currency ?? ""), Number(bar.Volume), ComparisonData.CsvCell(snapshot.Source),
                snapshot.RetrievedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), snapshot.IsStale ? "true" : "false").Append("\r\n");
        return text.ToString();
    }

    private static string Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
}
