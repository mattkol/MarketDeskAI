using System.Text.Json.Serialization;

namespace MarketDeskAI.Services.Models;

public sealed record WatchlistEntry(string Symbol, string? Exchange);

public sealed record Watchlist(Guid Id, string Name, IReadOnlyList<WatchlistEntry> Entries);

public sealed record Holding(Guid Id, string Symbol, string? Exchange, decimal Quantity, decimal CostPerUnit, string Currency);

public enum AlertCondition
{
    CloseAbove,
    CloseBelow,
    DailyChangeAbovePercent,
    DailyChangeBelowPercent
}

public sealed record PriceAlert(
    Guid Id, string Symbol, string? Exchange, AlertCondition Condition, decimal Threshold, bool Enabled,
    bool UseSampleData,
    DateTimeOffset? EvaluatedAt = null, decimal? LastClose = null, bool? Triggered = null,
    string? Source = null, DateTimeOffset? RetrievedAt = null, bool? IsStale = null,
    string? ExpectedCurrency = null, string? LastCurrency = null, bool? CurrencyVerified = null)
{
    [JsonIgnore]
    public bool? DisplayTriggered => CurrencyVerified == true ? Triggered : null;
}

public sealed record LocalWorkspace(
    IReadOnlyList<Watchlist> Watchlists,
    IReadOnlyList<Holding> Holdings,
    IReadOnlyList<PriceAlert> Alerts)
{
    public static LocalWorkspace Empty() => new([], [], []);
}
