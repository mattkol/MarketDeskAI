using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Services.Abstractions;

public interface ILocalWorkspaceStore
{
    Task<LocalWorkspace> ReadAsync(CancellationToken cancellationToken = default);
    Task<LocalWorkspace> UpdateAsync(Func<LocalWorkspace, LocalWorkspace> update, CancellationToken cancellationToken = default);
}
