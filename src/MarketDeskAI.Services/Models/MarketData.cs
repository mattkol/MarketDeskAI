namespace MarketDeskAI.Services.Models;

public sealed record Ticker(string Symbol, string Name, string? Exchange = null, string? Sector = null, string? Industry = null);

public sealed record EodBar(DateTimeOffset Date, decimal? Open, decimal? High, decimal? Low, decimal? Close, decimal? Volume, string Symbol, string? Currency, string? Exchange);

public sealed record MarketPage<T>(IReadOnlyList<T> Items, int Offset, int Count, int Total)
{
    public bool HasNext => Offset + Count < Total && Count > 0;
}

public sealed record MarketSnapshot<T>(T Data, string Source, DateTimeOffset RetrievedAt, bool IsStale);

public enum ReferenceCategory { Exchanges, Currencies, Timezones }

public sealed record MarketReference(string Code, string Name, string Details);
