namespace MarketDeskAI.Core.Infrastructure.MarketData;

public enum MarketDataError
{
    MissingCredential,
    InvalidCredential,
    PlanRestriction,
    RateLimit,
    QuotaExhausted,
    InvalidResponse,
    Network,
    Provider
}

public sealed class MarketDataException(MarketDataError error, string message) : Exception(message)
{
    public MarketDataError Error { get; } = error;
}
