namespace MarketDeskAI.Services.Abstractions;

public interface ICredentialStore
{
    Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default);

    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    Task DeleteAsync(string name, CancellationToken cancellationToken = default);
}
