# MarketDeskAI

A Windows WPF MVVM stock explorer built with .NET 11. Its market-data MVP supports ticker lookup and end-of-day history with tables and charts. It starts in synthetic sample mode without credentials or network access.

## Requirements

- Windows 10 version 2004 (build 19041) or later.
- .NET 11 SDK and Windows Desktop runtime.

## Build, test, and run

From the repository root in PowerShell:

```powershell
dotnet build .\MarketDeskAI.sln
dotnet test .\MarketDeskAI.sln
dotnet run --project .\src\MarketDeskAI\MarketDeskAI.csproj
```

Startup requires no credentials or network access. In **Ticker Search**, search for `DEMO` or `EXAMPLE`, select a result, and load details and history. These prices are synthetic, not market quotes. Search, detail, and history buttons use cached data if available; refresh buttons explicitly request fresh data. Next-page buttons request only one additional page. The history table and charts show the current page.

Marketstack history is scoped to the selected ticker and exchange MIC so listings with the same symbol are not mixed. If a listing has no exchange MIC, the app cannot safely load its live history.

To use Marketstack, enter your own key in **Settings**, save it, and uncheck sample mode. The selection applies immediately; save preferences to retain it after restart. Saving a key does not test the connection. Network requests occur only when you explicitly load or refresh data not already in the cache. Marketstack authenticates using a query-string key; the application does not log request URLs or provider error bodies. Protect external network traces because they may contain the key.

The Free plan was reported by the user to include EOD/history and ticker information. It is for non-commercial use and is limited to one year of history and 100 requests per month; verify current terms and your account's actual entitlement and usage with Marketstack. No live request or API-level entitlement check was performed during development. Data is end-of-day, not real-time or investment advice.

Preferences are stored in `%LOCALAPPDATA%\MarketDeskAI\settings.json`; cached results and their retrieval timestamps are in `MarketCache` alongside it. Cached data older than 24 hours is marked stale and is never refreshed automatically. The history table also shows each provider data timestamp. Refresh failures leave previously displayed data in place and report that it may be stale.

The request ledger in `%LOCALAPPDATA%\MarketDeskAI\request-budget.json` reserves one request before every Marketstack call, including failed or cancelled calls, and blocks further calls after 100 in a UTC calendar month. Its display is a **local estimate**, not the provider's authoritative balance: other applications, other Windows users, existing account usage, different provider billing periods, and deleted/reset local files are not tracked. Check the provider dashboard before relying on it.

## Solution structure

| Project | Responsibility |
|---|---|
| `src/MarketDeskAI.Services` | Framework-independent shared models and service contracts. |
| `src/MarketDeskAI.Core` | Marketstack client, cache and request ledger; sample data; navigation, view models, commands, settings and Windows DPAPI infrastructure. |
| `src/MarketDeskAI` | WPF views, ScottPlot charts, window and dependency injection. Views do not call HTTP or storage directly. |
| `src/MarketDeskAI.Tests` | Mocked HTTP, market-data workflow, navigation, settings, persistence, DPAPI, and dispatcher tests. |

Dependency direction is `MarketDeskAI -> Core -> Services`, with Tests referencing each project. Core targets `net11.0`, while the app targets `net11.0-windows10.0.19041` for WPF. The DPAPI implementation is Windows-only. Ticker Search and Settings are implemented; other feature routes remain placeholders.

### Task execution and UI dispatch

`TaskRunner` provides awaitable APIs for synchronous background work, native asynchronous work, and UI-thread continuations. Core depends on `IUiDispatcher`; the WPF app registers `MarketDeskAI.Dispatching.UIDispatcher` against its application dispatcher. UI callbacks are awaited, so their completion and exceptions remain observable.

- Use `RunSynchronousInBackgroundAsync` or `RunSynchronousInBackgroundWithResultAsync` for synchronous work; these use `Task.Run`.
- Use `RunAsync` for native async work such as I/O; it awaits the delegate directly and does not wrap async I/O in `Task.Run`. The delegate starts on the caller thread until its first await, so CPU-bound or blocking work should use the synchronous methods.
- Use a `...ThenOnUiAsync` method to dispatch a continuation. UI callbacks have a `Func<..., Task>` contract, so their completion and exceptions are observed; there is no fire-and-forget `Action` continuation.
- Cancellation tokens are passed to work and UI callbacks. Cancellation is cooperative after a delegate starts. Exceptions propagate through the returned Task; ViewModels should await it and handle failures in their existing command/state flow.

For example, a ViewModel can update UI-bound state after synchronous work:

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

For naturally asynchronous I/O, use `RunAsyncWithResultThenOnUiAsync` instead. The callback is entered on the WPF dispatcher and awaited; avoid `ConfigureAwait(false)` in UI callback code that must continue updating UI.

Credential data is encrypted with Windows DPAPI using the current-user scope and stored under `%LOCALAPPDATA%\MarketDeskAI\Credentials`. This protects secrets at rest for the current Windows user; it is not protection against malware or code running as that user.

## Current limitations

- Marketstack responses and account entitlements have not been verified with a live key. Provider response or plan changes may require updates.
- The local request count is not synchronized with Marketstack, and historical paging displays one page at a time.
- Dashboard, watchlists, portfolio, comparison, alerts, reference data, news, and assistant features remain placeholders.
