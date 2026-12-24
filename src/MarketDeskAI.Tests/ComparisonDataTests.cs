using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class ComparisonDataTests
{
    [Fact]
    public void AlignsOnSharedDatesAndNormalizesFromFirstSharedClose()
    {
        var first = Input("A", [Bar("A", 1, 10), Bar("A", 2, 20), Bar("A", 3, 30)]);
        var second = Input("B", [Bar("B", 2, 40), Bar("B", 3, 60), Bar("B", 4, 80)]);
        var result = ComparisonData.Align([first, second]);
        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { 100m, 150m }, result[0].Points.Select(point => point.Normalized));
        Assert.Equal(new[] { 100m, 150m }, result[1].Points.Select(point => point.Normalized));
        Assert.Equal(1, result[0].MissingDates);
        Assert.Equal(1, result[1].MissingDates);
        Assert.Equal(50m, result[0].ChangePercent);
    }

    [Fact]
    public void MissingCurrencyAllowsQualifiedComparisonWithoutInventingACurrency()
    {
        var first = Input("A", [Bar("A", 1, 10)]);
        var second = Input("B", [Bar("B", 2, 10)]);
        Assert.Empty(ComparisonData.Align([first, second]));
        var missingCurrency = Input("B", [Bar("B", 1, 10) with { Currency = null }, Bar("B", 2, 20) with { Currency = " " }]);
        var result = ComparisonData.Align([Input("A", [Bar("A", 1, 10), Bar("A", 2, 20)]), missingCurrency]);
        Assert.Equal(new[] { 100m, 200m }, result[1].Points.Select(point => point.Normalized));
        Assert.Null(result[1].Currency);
        Assert.True(result[1].HasUnknownCurrency);
        Assert.Equal("Unknown", result[1].CurrencyDisplay);
        Assert.All(result[1].Points, point => Assert.Null(point.Currency));
        var rows = ComparisonData.ToCsv(result).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(",10,\"\",100,", rows[3]);
        Assert.Contains("Currency consistency unverified", rows[3]);
    }

    [Fact]
    public void PartialCurrencyIsPreservedPerRowAndMarkedUnverified()
    {
        var input = Input("A", [Bar("A", 1, 10), Bar("A", 2, 20) with { Currency = null }]);
        var series = Assert.Single(ComparisonData.Align([input]));
        Assert.Equal("USD", series.Currency);
        Assert.True(series.HasUnknownCurrency);
        Assert.Equal("USD / unknown", series.CurrencyDisplay);
        var rows = ComparisonData.ToCsv([series]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(",10,\"USD\",100,", rows[1]);
        Assert.Contains(",20,\"\",200,", rows[2]);
        Assert.All(rows.Skip(1), row => Assert.Contains("Currency consistency unverified", row));
    }

    [Fact]
    public void KnownCurrencyChangeIsRejectedEvenOnNonSharedDates()
    {
        var first = Input("A", [Bar("A", 1, 10), Bar("A", 2, 20) with { Currency = "EUR" }]);
        var second = Input("B", [Bar("B", 1, 10)]);
        var error = Assert.Throws<ComparisonCurrencyException>(() => ComparisonData.Align([first, second]));
        Assert.Contains("USD on 2026-01-01", error.Message);
        Assert.Contains("EUR on 2026-01-02", error.Message);
        Assert.Equal(new DateOnly(2026, 1, 2), error.SuggestedFrom);
    }

    [Fact]
    public void CurrencyOnAdditionalPagesIsValidatedAndUnknownRowsRemainUnknown()
    {
        var first = Input("A", [Bar("A", 2, 20)]);
        var secondPage = first.Snapshot with { Data = new([Bar("A", 1, 10) with { Currency = null }], 1, 1, 2) };
        var input = first with { AdditionalPages = [secondPage] };
        var series = Assert.Single(ComparisonData.Align([input]));
        Assert.True(series.HasUnknownCurrency);
        Assert.Null(series.Points[0].Currency);
        Assert.Equal("USD", series.Points[1].Currency);
        input = input with { AdditionalPages = [secondPage with { Data = new([Bar("A", 1, 10) with { Currency = "EUR" }], 1, 1, 2) }] };
        Assert.Throws<ComparisonCurrencyException>(() => ComparisonData.Align([input]));
    }

    [Fact]
    public void SuggestedStartFollowsTheLastKnownCurrencyChange()
    {
        var input = Input("A", [Bar("A", 1, 10), Bar("A", 2, 20) with { Currency = "EUR" },
            Bar("A", 3, 30) with { Currency = null }, Bar("A", 4, 40), Bar("A", 5, 50) with { Currency = null }]);
        var error = Assert.Throws<ComparisonCurrencyException>(() => ComparisonData.Align([input]));
        Assert.Equal(new DateOnly(2026, 1, 4), error.SuggestedFrom);
        Assert.Contains("EUR on 2026-01-02", error.Message);
        Assert.Contains("USD on 2026-01-04", error.Message);
    }

    [Fact]
    public void ReportsDateBoundaryForTheReportedCurrencyPattern()
    {
        EodBar On(int day, string currency) => new(new DateTimeOffset(2026, 9, day, 0, 0, 0, TimeSpan.Zero),
            null, null, null, 10, 100, "MSFT", currency, "XNAS");
        var msft = new ComparisonInput("MSFT", "XNAS",
            new(new([On(24, "EUR"), On(25, "USD"), On(26, "USD")], 0, 3, 3), "fixture", DateTimeOffset.UtcNow, false));
        var error = Assert.Throws<ComparisonCurrencyException>(() => ComparisonData.Align([msft]));
        Assert.Equal(new DateOnly(2026, 9, 25), error.SuggestedFrom);
        Assert.Contains("EUR on 2026-09-24", error.Message);
        Assert.Contains("USD on 2026-09-26", error.Message);
    }

    [Fact]
    public void CsvEscapesFieldsAndIncludesCurrencyUnitsAndSource()
    {
        var snapshot = Input("A", [Bar("A", 1, 10)]) with
        {
            Snapshot = Input("A", [Bar("A", 1, 10)]).Snapshot with { Source = "=source,\"quoted\"" }
        };
        var csv = ComparisonData.ToCsv(ComparisonData.Align([snapshot]));
        Assert.Contains("Currency,Normalized index (start=100),Volume (reported units)", csv);
        Assert.Contains("\"'=source,\"\"quoted\"\"\"", csv);
        Assert.Contains(",10,\"USD\",100,", csv);
    }

    [Fact]
    public void MixedPageProvenanceIsRetainedPerPointAndInCsv()
    {
        var old = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var recent = old.AddDays(10);
        var input = new ComparisonInput("A", "TEST",
            new(new([Bar("A", 2, 20)], 0, 1, 2), "fixture", recent, false))
        {
            AdditionalPages = [new(new([Bar("A", 1, 10)], 1, 1, 2), "fixture", old, true)]
        };
        var result = Assert.Single(ComparisonData.Align([input]));
        Assert.True(result.IsStale);
        Assert.Equal(old, result.RetrievedAt);
        Assert.True(result.Points[0].IsStale);
        Assert.False(result.Points[1].IsStale);
        var rows = ComparisonData.ToCsv([result]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(old.ToString("O"), rows[1]);
        Assert.Contains(",true,", rows[1]);
        Assert.Contains(recent.ToString("O"), rows[2]);
        Assert.Contains(",false,", rows[2]);
        Assert.Contains("All reported pages loaded", rows[1]);
    }

    [Fact]
    public void OverlappingHistoryPagesAreRejectedRatherThanClaimingCompleteCoverage()
    {
        var first = Input("A", [Bar("A", 1, 10)]);
        var input = first with { AdditionalPages = [first.Snapshot] };
        Assert.Throws<InvalidDataException>(() => ComparisonData.Align([input]));
    }

    private static ComparisonInput Input(string symbol, EodBar[] bars) =>
        new(symbol, "TEST", new MarketSnapshot<MarketPage<EodBar>>(new(bars, 0, bars.Length, bars.Length),
            "fixture", DateTimeOffset.UtcNow, false));
    private static EodBar Bar(string symbol, int day, decimal close) =>
        new(new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), null, null, null, close, 100, symbol, "USD", "TEST");
}
