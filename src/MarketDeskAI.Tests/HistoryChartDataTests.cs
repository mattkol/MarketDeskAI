using MarketDeskAI.Services.Models;
using MarketDeskAI.Views;

namespace MarketDeskAI.Tests;

public sealed class HistoryChartDataTests
{
    [Fact]
    public void MapsCompleteOhlcAndVolumeInReportedDateOrder()
    {
        var firstDate = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.FromHours(5));
        var secondDate = firstDate.AddDays(1);
        var chart = HistoryChartData.FromHistory([
            Row(secondDate, 13, 16, 11, 12, 250, "USD"),
            Row(firstDate, 10, 15, 9, 14, 125, "USD")
        ]);

        Assert.Equal(2, chart.Candles.Length);
        var candle = chart.Candles[0];
        Assert.Equal(firstDate.DateTime, candle.DateTime);
        Assert.Equal(TimeSpan.FromDays(1), candle.TimeSpan);
        Assert.Equal(10, candle.Open);
        Assert.Equal(15, candle.High);
        Assert.Equal(9, candle.Low);
        Assert.Equal(14, candle.Close);
        Assert.Equal(firstDate.DateTime.ToOADate(), chart.Volumes[0].Position);
        Assert.Equal(125, chart.Volumes[0].Value);
        Assert.Equal(secondDate.DateTime.ToOADate(), chart.Volumes[1].Position);
        Assert.Equal(250, chart.Volumes[1].Value);
        Assert.Equal("Price (USD)", chart.PriceAxisLabel);
        Assert.Empty(chart.PriceMessage);
        Assert.Empty(chart.VolumeMessage);
    }

    [Fact]
    public void OmitsIncompleteOrInvalidPricesAndVolumesIndependently()
    {
        var date = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var chart = HistoryChartData.FromHistory([
            Row(date, 10, 12, 9, 11, null, "USD"),
            Row(date.AddDays(1), 10, null, 9, 11, 0, "USD"),
            Row(date.AddDays(2), 10, 9, 8, 11, 100, "USD"),
            Row(date.AddDays(3), 10, 12, 9, 11, -1, "USD"),
            Row(DateTimeOffset.MinValue, 10, 12, 9, 11, 20, "USD")
        ]);

        Assert.Equal(2, chart.Candles.Length);
        Assert.Equal(2, chart.Volumes.Length);
        Assert.Equal(0, chart.Volumes[0].Value);
        Assert.Equal(100, chart.Volumes[1].Value);
        Assert.Contains("3 of 5 rows omitted", chart.PriceMessage);
        Assert.Contains("3 of 5 rows omitted", chart.VolumeMessage);
    }

    [Fact]
    public void EmptyAndUnusablePagesExplainWhyChartsAreEmpty()
    {
        var empty = HistoryChartData.FromHistory([]);
        Assert.Empty(empty.Candles);
        Assert.Empty(empty.Volumes);
        Assert.Equal("No history on this page.", empty.PriceMessage);
        Assert.Equal("No history on this page.", empty.VolumeMessage);

        var chart = HistoryChartData.FromHistory([
            Row(DateTimeOffset.UtcNow, null, null, null, 15, null, null)
        ]);
        Assert.Empty(chart.Candles);
        Assert.Empty(chart.Volumes);
        Assert.Contains("No valid OHLC rows", chart.PriceMessage);
        Assert.Contains("No valid volume rows", chart.VolumeMessage);
    }

    [Fact]
    public void MixedCurrenciesAndOverlappingTimestampsAreDisclosed()
    {
        var date = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var chart = HistoryChartData.FromHistory([
            Row(date, 10, 12, 9, 11, 100, "USD"),
            Row(date, 10, 12, 9, 11, 200, "EUR"),
            Row(date.AddDays(1), 10, 12, 9, 11, 300, null)
        ]);

        Assert.Equal("Price", chart.PriceAxisLabel);
        Assert.Contains("currency is missing or varies", chart.PriceMessage);
        Assert.Contains("timestamp and overlap", chart.PriceMessage);
        Assert.Contains("timestamp and overlap", chart.VolumeMessage);
    }

    private static EodBar Row(DateTimeOffset date, decimal? open, decimal? high, decimal? low,
        decimal? close, decimal? volume, string? currency) =>
        new(date, open, high, low, close, volume, "DEMO", currency, "SAMPLE");
}
