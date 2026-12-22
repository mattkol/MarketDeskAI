# MarketDeskAI

A Windows WPF MVVM stock explorer foundation built with .NET 11. The current checkpoint is intentionally offline: it provides navigation, local preferences, a Windows-protected credential store, and placeholder views, but it does not call Marketstack, an AI provider, or any other network service.

## Requirements

- Windows 10 version 2004 (build 19041) or later.
- .NET 11 SDK and Windows Desktop runtime.

The CLI build was verified with .NET SDK 11.0.101 and Windows Desktop runtime 11.0.1. The installed Visual Studio version was not verified for .NET 11; use the CLI commands below unless your IDE installation supports the target.

## Build, test, and run

From the repository root in PowerShell:

```powershell
dotnet build .\MarketDeskAI.sln
dotnet test .\MarketDeskAI.sln
dotnet run --project .\src\MarketDeskAI\MarketDeskAI.csproj
```

Startup is configured not to require credentials or network access. Sample mode is enabled by default. Settings can be changed in the Settings view and are saved to `%LOCALAPPDATA%\MarketDeskAI\settings.json`. A credential-storage service is available for future provider setup; the current UI does not accept or configure API keys.

## Solution structure

| Project | Responsibility |
|---|---|
| `src/MarketDeskAI.Services` | Framework-independent shared model/service-contract boundary for market/business types and rules, not UI or infrastructure. It currently holds settings and navigation definitions; it has no project/package dependencies, and Core depends on it. |
| `src/MarketDeskAI.Core` | Use cases, navigation, view models, commands, and settings/credential interfaces, with persistence and Windows DPAPI implementations under `Infrastructure`. Targets `net11.0`, references Services, and owns the `System.Security.Cryptography.ProtectedData` package dependency. |
| `src/MarketDeskAI` | WPF presentation/startup project: XAML views, window, UI composition, and dependency injection. Targets `net11.0-windows10.0.19041` and consumes Core. Views bind to view models and do not call HTTP, storage, or AI services directly. |
| `src/MarketDeskAI.Tests` | Navigation, shell, settings, persistence, DPAPI, and task-runner tests, including the WPF dispatcher adapter. |

The disposable Phase 0 chart/package prototype was removed after validation. Its findings and historical build results remain in [PHASE0.md](PHASE0.md).

Dependency direction is `MarketDeskAI -> Core -> Services`, with Tests referencing MarketDeskAI (to test the WPF dispatcher adapter), Core, and Services. Services has no project or package dependencies; Core targets `net11.0` and owns the `System.Security.Cryptography.ProtectedData` dependency, while the app targets `net11.0-windows10.0.19041` for WPF. The DPAPI implementation is Windows-only. The shell exposes eleven routes: Dashboard, Market Overview, Ticker Search, Watchlists, Portfolio, Compare, Alerts, News & Events, AI Assistant, Data Sources, and Settings. Every route has a dedicated ViewModel and WPF View type. The ten feature routes reuse a shared placeholder layout and remain feature-free; Settings has its own local-preferences view. All pages use a shared loading/empty/error state presentation.

### Task execution and UI dispatch

The supplied `C:\ProjectDurbar\src\support\TaskRunner.cs` was reviewed read-only and was not copied or modified. Its public `async void Execute` methods cannot be awaited, its `Task.Run` wrappers only support synchronous delegates, and its nested `DispatcherFrame`/`Dispatcher.CurrentDispatcher` dispatch can target the wrong dispatcher. The exception callback is also fire-and-forget. Core has a Task-returning `TaskRunner` and `IUiDispatcher`; the WPF app implements that contract in `MarketDeskAI.Dispatching.UIDispatcher`, registered against the app's actual dispatcher, and async UI callbacks are awaited.

- Use `RunSynchronousInBackgroundAsync` or `RunSynchronousInBackgroundWithResultAsync` for synchronous work; these use `Task.Run`.
- Use `RunAsync` for native async work such as I/O; it awaits the delegate directly and does not wrap async I/O in `Task.Run`. The delegate starts on the caller thread until its first await, so CPU-bound or blocking work should use the synchronous methods.
- Use a `...ThenOnUiAsync` method to dispatch a continuation. UI callbacks have a `Func<..., Task>` contract, so their completion and exceptions are observed; there is no fire-and-forget `Action` continuation.
- Cancellation tokens are passed to work and UI callbacks. Cancellation is cooperative after a delegate starts. Exceptions propagate through the returned Task; ViewModels should await it and handle failures in their existing command/state flow.

The WPF dispatcher is registered with `TaskRunner` in app startup. A ViewModel can update UI-bound state after synchronous work like this:

```csharp
await _taskRunner.RunSynchronousInBackgroundWithResultThenOnUiAsync(
    token => BuildSnapshot(token),
    (snapshot, _) =>
    {
        Snapshot = snapshot;
        return Task.CompletedTask;
    },
    cancellationToken);
```

For naturally asynchronous I/O, use `RunAsyncWithResultThenOnUiAsync` instead. The callback is entered on the WPF dispatcher and awaited; avoid `ConfigureAwait(false)` in UI callback code that must continue updating UI. No product feature was added just to consume this infrastructure.

Credential data is encrypted with Windows DPAPI using the current-user scope and stored under `%LOCALAPPDATA%\MarketDeskAI\Credentials`. This protects secrets at rest for the current Windows user; it is not protection against malware or code running as that user. No real credentials are present in the repository or used by tests.

## Current limitations

- No Marketstack, OpenRouter, or Ollama requests are made; the project needs no API keys to start.
- Pages are placeholders, not market-data, portfolio, alert, news, or assistant features.
- User-reported Marketstack Free Plan entitlements and the non-commercial showcase scope are recorded in [PHASE0.md](PHASE0.md). No live API request or independent entitlement test has been performed.
- The app window was observed during a bounded launch, but interactive navigation/settings and visual smoke coverage were not verified; details are recorded in [PHASE1.md](PHASE1.md).

See [PHASE0.md](PHASE0.md) for readiness research and [PHASE1.md](PHASE1.md) for implementation and verification evidence.
