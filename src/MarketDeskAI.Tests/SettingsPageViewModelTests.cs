using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Security;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using System.Security.Cryptography;

namespace MarketDeskAI.Tests;

public sealed class SettingsPageViewModelTests
{
    [Fact]
    public async Task SavedMarketstackKeyIsReportedAfterReload()
    {
        var credentials = new RecordingCredentials();
        await credentials.SaveAsync(MarketstackCredential.Name, "synthetic-key");
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);

        await viewModel.LoadAsync();

        Assert.Equal(CredentialStatus.Saved, viewModel.MarketstackKeyStatus);
        Assert.Equal(MarketstackCredential.Name, credentials.ReadName);
    }

    [Fact]
    public async Task KeyStatusTracksSaveDeleteAndPreferenceOperations()
    {
        var credentials = new RecordingCredentials();
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        await viewModel.LoadAsync();
        Assert.Equal(CredentialStatus.NotSaved, viewModel.MarketstackKeyStatus);
        await viewModel.SaveMarketstackKeyAsync(" synthetic-key ");
        Assert.Equal(CredentialStatus.Saved, viewModel.MarketstackKeyStatus);
        await viewModel.SaveAsync();
        Assert.Equal(CredentialStatus.Saved, viewModel.MarketstackKeyStatus);
        await viewModel.DeleteMarketstackKeyAsync();
        Assert.Equal(CredentialStatus.NotSaved, viewModel.MarketstackKeyStatus);
        Assert.Contains(nameof(viewModel.MarketstackKeyStatus), changes);
        Assert.Contains(nameof(viewModel.MarketstackKeyStatusText), changes);
        Assert.DoesNotContain("synthetic-key", viewModel.MarketstackKeyStatusText);
    }

    [Fact]
    public async Task CredentialFailuresAreUnavailableAndDoNotExposeErrorDetails()
    {
        var credentials = new RecordingCredentials { GetError = new CryptographicException("sensitive detail") };
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);

        await viewModel.LoadAsync();
        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
        Assert.DoesNotContain("sensitive detail", viewModel.MarketstackKeyStatusText);

        credentials.SaveError = new IOException("sensitive detail");
        await viewModel.SaveMarketstackKeyAsync("synthetic-key");
        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
        Assert.Equal(PageContentState.Error, viewModel.State.State);
        Assert.DoesNotContain("sensitive detail", viewModel.State.Message);

        credentials.DeleteError = new UnauthorizedAccessException("sensitive detail");
        await viewModel.DeleteMarketstackKeyAsync();
        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
        Assert.Equal(PageContentState.Error, viewModel.State.State);
        Assert.DoesNotContain("sensitive detail", viewModel.State.Message);
        await viewModel.SaveAsync();
        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
    }

    [Fact]
    public async Task MissingCredentialStoreIsNotReportedAsMissingKey()
    {
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));

        await viewModel.LoadAsync();

        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
        await viewModel.SaveMarketstackKeyAsync("synthetic-key");
        Assert.Equal(PageContentState.Error, viewModel.State.State);
    }

    [Fact]
    public async Task CanceledCredentialReadDoesNotReportAnOldStatus()
    {
        var credentials = new RecordingCredentials();
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);
        await viewModel.SaveMarketstackKeyAsync("synthetic-key");
        credentials.GetError = new OperationCanceledException();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => viewModel.LoadAsync());

        Assert.Equal(CredentialStatus.Unavailable, viewModel.MarketstackKeyStatus);
    }

    [Fact]
    public async Task CredentialStatusLoadsEvenWhenPreferencesCannotBeRead()
    {
        var credentials = new RecordingCredentials();
        await credentials.SaveAsync(MarketstackCredential.Name, "synthetic-key");
        var viewModel = new SettingsPageViewModel(new FailingSettingsStore(), credentials);

        await viewModel.LoadAsync();

        Assert.Equal(PageContentState.Error, viewModel.State.State);
        Assert.Equal(CredentialStatus.Saved, viewModel.MarketstackKeyStatus);
    }

    [Fact]
    public async Task PendingReadCannotOverwriteLaterSaveStatus()
    {
        var credentials = new RecordingCredentials
        {
            ReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ContinueRead = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);

        var loading = viewModel.LoadAsync();
        await credentials.ReadStarted.Task;
        var saving = viewModel.SaveMarketstackKeyAsync("synthetic-key");
        Assert.False(saving.IsCompleted);
        credentials.ContinueRead.SetResult();
        await Task.WhenAll(loading, saving);

        Assert.Equal(CredentialStatus.Saved, viewModel.MarketstackKeyStatus);
    }

    [Fact]
    public async Task DpapiCredentialStatusSurvivesFreshStoreAndViewModel()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"MarketDeskAI-{Guid.NewGuid():N}");
        try
        {
            var settings = new TestSettingsStore(new AppSettings());
            var first = new SettingsPageViewModel(settings, new WindowsDpapiCredentialStore(directory));
            await first.SaveMarketstackKeyAsync("synthetic-key");

            var reloaded = new SettingsPageViewModel(settings, new WindowsDpapiCredentialStore(directory));
            await reloaded.LoadAsync();
            Assert.Equal(CredentialStatus.Saved, reloaded.MarketstackKeyStatus);

            await reloaded.DeleteMarketstackKeyAsync();
            var afterDelete = new SettingsPageViewModel(settings, new WindowsDpapiCredentialStore(directory));
            await afterDelete.LoadAsync();
            Assert.Equal(CredentialStatus.NotSaved, afterDelete.MarketstackKeyStatus);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MarketstackKeyUsesSameCredentialForSaveAndDelete()
    {
        var credentials = new RecordingCredentials();
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);

        await viewModel.SaveMarketstackKeyAsync(" synthetic-key ");
        Assert.Equal("marketstack", credentials.Name);
        Assert.Equal("synthetic-key", credentials.Secret);

        await viewModel.DeleteMarketstackKeyAsync();
        Assert.Equal("marketstack", credentials.DeletedName);
    }

    [Fact]
    public async Task LoadAsync_UpdatesSettingsAndState()
    {
        var settingsStore = new TestSettingsStore(new AppSettings
        {
            UseSampleData = false,
            StartupPageId = "watchlists"
        });
        var viewModel = new SettingsPageViewModel(settingsStore);

        await viewModel.LoadAsync();

        Assert.False(viewModel.UseSampleData);
        Assert.Equal("watchlists", viewModel.StartupPageId);
        Assert.Equal(PageContentState.Empty, viewModel.State.State);
        Assert.Equal("Settings loaded", viewModel.State.Title);
    }

    [Fact]
    public async Task SaveAsync_PersistsCurrentSettingsAndReportsSuccess()
    {
        var settingsStore = new TestSettingsStore(new AppSettings());
        var viewModel = new SettingsPageViewModel(settingsStore)
        {
            UseSampleData = false,
            StartupPageId = "compare"
        };

        await viewModel.SaveAsync();

        Assert.Equal(new AppSettings
        {
            UseSampleData = false,
            StartupPageId = "compare"
        }, settingsStore.SavedSettings);
        Assert.Equal("Settings saved", viewModel.State.Title);
    }

    private sealed class FailingSettingsStore : ISettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<AppSettings>(new IOException("settings unavailable"));

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingCredentials : ICredentialStore
    {
        public string? Name { get; private set; }
        public string? ReadName { get; private set; }
        public string? Secret { get; private set; }
        public string? DeletedName { get; private set; }
        public Exception? GetError { get; set; }
        public Exception? SaveError { get; set; }
        public Exception? DeleteError { get; set; }
        public TaskCompletionSource? ReadStarted { get; set; }
        public TaskCompletionSource? ContinueRead { get; set; }

        public Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default)
        {
            if (SaveError is not null) return Task.FromException(SaveError);
            Name = name;
            Secret = secret;
            return Task.CompletedTask;
        }

        public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
        {
            ReadName = name;
            if (GetError is not null) throw GetError;
            ReadStarted?.SetResult();
            if (ContinueRead is not null) await ContinueRead.Task.WaitAsync(cancellationToken);
            return Secret;
        }

        public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
        {
            if (DeleteError is not null) return Task.FromException(DeleteError);
            DeletedName = name;
            Secret = null;
            return Task.CompletedTask;
        }
    }
}
