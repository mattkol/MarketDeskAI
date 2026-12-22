using MarketDeskAI.Services.Models;
using MarketDeskAI.Core.Infrastructure.Settings;

namespace MarketDeskAI.Tests;

public sealed class JsonSettingsStoreTests
{
    [Fact]
    public async Task LoadAsync_WhenFileDoesNotExist_ReturnsSampleFriendlyDefaults()
    {
        var path = CreateTemporarySettingsPath();

        try
        {
            var store = new JsonSettingsStore(path);

            var settings = await store.LoadAsync();

            Assert.True(settings.UseSampleData);
            Assert.Equal(AppSettings.DefaultStartupPageId, settings.StartupPageId);
        }
        finally
        {
            DeleteTemporaryDirectory(path);
        }
    }

    [Fact]
    public async Task SaveAsync_RoundTripsSettings()
    {
        var path = CreateTemporarySettingsPath();

        try
        {
            var store = new JsonSettingsStore(path);
            var expected = new AppSettings
            {
                UseSampleData = false,
                StartupPageId = "alerts"
            };

            await store.SaveAsync(expected);
            var actual = await store.LoadAsync();

            Assert.Equal(expected, actual);
        }
        finally
        {
            DeleteTemporaryDirectory(path);
        }
    }

    private static string CreateTemporarySettingsPath() =>
        Path.Combine(Path.GetTempPath(), $"MarketDeskAI-{Guid.NewGuid():N}", "settings.json");

    private static void DeleteTemporaryDirectory(string settingsPath)
    {
        var directory = Path.GetDirectoryName(settingsPath);
        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
