using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

internal sealed class TestSettingsStore(AppSettings settings) : ISettingsStore
{
    public AppSettings? SavedSettings { get; private set; }

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(settings);

    public Task SaveAsync(AppSettings updatedSettings, CancellationToken cancellationToken = default)
    {
        SavedSettings = updatedSettings;
        return Task.CompletedTask;
    }
}
