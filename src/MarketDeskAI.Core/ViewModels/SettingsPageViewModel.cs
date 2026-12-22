using System.Text.Json;
using System.Security.Cryptography;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class SettingsPageViewModel : PageViewModel
{
    private readonly ISettingsStore _settingsStore;
    private readonly ICredentialStore? _credentials;
    private bool _useSampleData = true;
    private string _startupPageId = AppSettings.DefaultStartupPageId;

    public SettingsPageViewModel(ISettingsStore settingsStore, ICredentialStore? credentials = null)
        : base(PageCatalog.All.Single(page => page.Id == "settings"))
    {
        _settingsStore = settingsStore;
        _credentials = credentials;
        AvailablePages = PageCatalog.All;
        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
    }

    public IReadOnlyList<PageDefinition> AvailablePages { get; }

    public bool UseSampleData
    {
        get => _useSampleData;
        set => SetProperty(ref _useSampleData, value);
    }

    public string StartupPageId
    {
        get => _startupPageId;
        set => SetProperty(ref _startupPageId, value);
    }

    public AsyncRelayCommand SaveCommand { get; }

    public async Task SaveMarketstackKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (_credentials is null)
        {
            State.ShowError("Credential storage is unavailable.");
            return;
        }
        try
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                State.ShowError("Enter a key before saving.");
                return;
            }
            await _credentials.SaveAsync(MarketstackClient.CredentialName, key.Trim(), cancellationToken);
            State.ShowEmpty("Key saved", "The key is protected for this Windows user. No connection was made.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            State.ShowError("The key could not be saved in Windows-protected storage.");
        }
    }

    public async Task DeleteMarketstackKeyAsync(CancellationToken cancellationToken = default)
    {
        if (_credentials is null) { State.ShowError("Credential storage is unavailable."); return; }
        try
        {
            await _credentials.DeleteAsync(MarketstackClient.CredentialName, cancellationToken);
            State.ShowEmpty("Key removed", "The saved Marketstack key was removed.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            State.ShowError("The key could not be removed from Windows-protected storage.");
        }
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        State.ShowLoading("Loading saved preferences...");
        try
        {
            var settings = await _settingsStore.LoadAsync(cancellationToken);
            UseSampleData = settings.UseSampleData;
            StartupPageId = AvailablePages.Any(page => page.Id == settings.StartupPageId)
                ? settings.StartupPageId
                : AppSettings.DefaultStartupPageId;
            State.ShowEmpty("Settings loaded", "Preferences are stored locally for this Windows user.");
        }
        catch (JsonException exception)
        {
            State.ShowError($"The settings file is invalid. {exception.Message}");
        }
        catch (IOException exception)
        {
            State.ShowError($"Settings could not be read. {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            State.ShowError($"Settings access was denied. {exception.Message}");
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        State.ShowLoading("Saving preferences...");
        var settings = new AppSettings
        {
            UseSampleData = UseSampleData,
            StartupPageId = StartupPageId
        };

        try
        {
            await _settingsStore.SaveAsync(settings, cancellationToken);
            State.ShowEmpty("Settings saved", "Your preferences will be used the next time the app starts.");
        }
        catch (IOException exception)
        {
            State.ShowError($"Settings could not be saved. {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            State.ShowError($"Settings access was denied. {exception.Message}");
        }
    }
}
