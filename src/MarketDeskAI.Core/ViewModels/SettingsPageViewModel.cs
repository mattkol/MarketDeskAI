using System.Text.Json;
using System.Security.Cryptography;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public enum CredentialStatus
{
    Unknown,
    Saved,
    NotSaved,
    Unavailable
}

public sealed class SettingsPageViewModel : PageViewModel
{
    private readonly ISettingsStore _settingsStore;
    private readonly ICredentialStore? _credentials;
    private readonly SemaphoreSlim _credentialOperation = new(1, 1);
    private bool _useSampleData = true;
    private string _startupPageId = AppSettings.DefaultStartupPageId;
    private CredentialStatus _marketstackKeyStatus = CredentialStatus.Unknown;

    public SettingsPageViewModel(ISettingsStore settingsStore, ICredentialStore? credentials = null)
        : base(PageCatalog.All.Single(page => page.Id == "settings"))
    {
        _settingsStore = settingsStore;
        _credentials = credentials;
        AvailablePages = PageCatalog.All;
        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
        DeleteKeyCommand = new AsyncRelayCommand(() => DeleteMarketstackKeyAsync());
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
    public AsyncRelayCommand DeleteKeyCommand { get; }

    public CredentialStatus MarketstackKeyStatus
    {
        get => _marketstackKeyStatus;
        private set
        {
            if (SetProperty(ref _marketstackKeyStatus, value))
                OnPropertyChanged(nameof(MarketstackKeyStatusText));
        }
    }

    public string MarketstackKeyStatusText => MarketstackKeyStatus switch
    {
        CredentialStatus.Saved => "A key is saved locally. It has not been verified.",
        CredentialStatus.NotSaved => "No key is saved locally.",
        CredentialStatus.Unavailable => "Key status is unavailable. Check Windows-protected storage.",
        _ => "Key status has not been checked."
    };

    public async Task SaveMarketstackKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (_credentials is null)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            State.ShowError("Credential storage is unavailable.");
            return;
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            State.ShowError("Enter a key before saving.");
            return;
        }

        await _credentialOperation.WaitAsync(cancellationToken);
        try
        {
            await _credentials.SaveAsync(MarketstackCredential.Name, key.Trim(), cancellationToken);
            MarketstackKeyStatus = CredentialStatus.Saved;
            State.ShowEmpty("Key saved", "The key is protected for this Windows user. No connection was made.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            State.ShowError("The key could not be saved in Windows-protected storage.");
        }
        catch (OperationCanceledException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            throw;
        }
        finally
        {
            _credentialOperation.Release();
        }
    }

    public async Task DeleteMarketstackKeyAsync(CancellationToken cancellationToken = default)
    {
        if (_credentials is null)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            State.ShowError("Credential storage is unavailable.");
            return;
        }
        await _credentialOperation.WaitAsync(cancellationToken);
        try
        {
            await _credentials.DeleteAsync(MarketstackCredential.Name, cancellationToken);
            MarketstackKeyStatus = CredentialStatus.NotSaved;
            State.ShowEmpty("Key removed", "The saved Marketstack key was removed.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            State.ShowError("The key could not be removed from Windows-protected storage.");
        }
        catch (OperationCanceledException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            throw;
        }
        finally
        {
            _credentialOperation.Release();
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

        await LoadMarketstackKeyStatusAsync(cancellationToken);
    }

    private async Task LoadMarketstackKeyStatusAsync(CancellationToken cancellationToken)
    {
        if (_credentials is null)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            return;
        }

        await _credentialOperation.WaitAsync(cancellationToken);
        try
        {
            var key = await _credentials.GetAsync(MarketstackCredential.Name, cancellationToken);
            MarketstackKeyStatus = string.IsNullOrWhiteSpace(key) ? CredentialStatus.NotSaved : CredentialStatus.Saved;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
        }
        catch (OperationCanceledException)
        {
            MarketstackKeyStatus = CredentialStatus.Unavailable;
            throw;
        }
        finally
        {
            _credentialOperation.Release();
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
