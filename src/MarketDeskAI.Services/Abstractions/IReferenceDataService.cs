using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.Abstractions;

public interface IReferenceDataClient
{
    Task<MarketPage<MarketReference>> GetReferenceAsync(ReferenceCategory category, int offset, CancellationToken token);
}

public interface IReferenceDataService
{
    Task<MarketSnapshot<MarketPage<MarketReference>>?> GetCachedReferenceAsync(ReferenceCategory category, int offset, CancellationToken token);
    Task<MarketSnapshot<MarketPage<MarketReference>>> GetReferenceAsync(ReferenceCategory category, int offset, bool refresh, CancellationToken token);
}
