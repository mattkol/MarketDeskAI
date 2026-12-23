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

The price chart shows daily OHLC candlesticks; volume is shown separately in reported units. Incomplete or invalid rows are omitted independently from each chart and counted in its notice. Dates are displayed as reported, and missing or mixed price currencies are flagged. Drag a chart to pan or use the mouse wheel to zoom without scrolling the page.

Enter a symbol in the editable selector and select Search, or open its dropdown to choose a listing from the current results page. Listings show their names and exchange MICs; selecting one does not request details or history. Next results continues the original search until the search text or mode is changed.

The first cached catalog page for the current mode is restored automatically without a provider request. If none is cached, select **Browse symbols** to load it; use **Next results** for more pages. In sample mode the catalog contains only the two synthetic symbols. In Marketstack mode each uncached page uses one request from the local budget; cached pages can be stale and are labeled. To refresh the first catalog page, clear the selector and choose **Refresh search**. Marketstack's catalog and endpoint availability depend on the provider and account plan; the app does not download the entire catalog automatically.

Sample mode contains only `DEMO` and `EXAMPLE`, so real symbols such as `MSFT` return no matches. To search real tickers, configure Marketstack in **Settings** and turn off **Use offline/sample data by default**.

Ticker requests show an indeterminate progress bar while the request and local usage update are running; their completion percentage is not known.

Marketstack history is scoped to the selected ticker and exchange MIC so listings with the same symbol are not mixed. If a listing has no exchange MIC, the app cannot safely load its live history.

Search results without a provider-supplied name display "Name unavailable"; a usable ticker symbol is still required.

To use Marketstack, enter your own key in **Settings**, save it, and uncheck sample mode. The selection applies immediately; save preferences to retain it after restart. Saving a key does not test the connection. Network requests occur only when you explicitly load or refresh data not already in the cache. Marketstack authenticates using a query-string key; the application does not log request URLs or provider error bodies. Protect external network traces because they may contain the key.

Invalid response errors identify the failing operation and section (such as JSON, pagination, ticker records, or ticker details) without displaying the response body. Share the status text if troubleshooting; never share the key or request URL.

The Free plan was reported by the user to include EOD/history and ticker information. It is for non-commercial use and is limited to one year of history and 100 requests per month; verify current terms and your account's actual entitlement and usage with Marketstack. No independent live request or API-level entitlement check was performed as part of automated verification. Data is end-of-day, not real-time or investment advice.

Preferences are stored in `%LOCALAPPDATA%\MarketDeskAI\settings.json`; cached results, retrieval timestamps, and the request ledger are stored in the embedded SQLite database `%LOCALAPPDATA%\MarketDeskAI\market-data.db`. Cached data older than 24 hours is marked stale and is never refreshed automatically. The history table also shows each provider data timestamp. Refresh failures leave previously displayed data in place and report that it may be stale.

The request ledger reserves one request before every Marketstack call, including failed or cancelled calls, and blocks further calls after 100 in a UTC calendar month. Its display is a **local estimate**, not the provider's authoritative balance: other applications, other Windows users, existing account usage, different provider billing periods, and deleted/reset local files are not tracked. Check the provider dashboard before relying on it.

Existing `request-budget.json` data is imported once, and entries in the old `MarketCache` folder are imported when requested. The JSON files remain as backups but are not updated afterward. Do not run or revert to an older app version after migration: its separate ledger will diverge and may allow requests beyond the local limit. Database and migration errors are reported rather than silently resetting the ledger or requesting new data. If the database is deleted or restored from an old backup, its request count may no longer reflect usage; check the provider dashboard before continuing.

## Solution structure

| Project | Responsibility |
|---|---|
| `src/MarketDeskAI.Services` | Marketstack and sample providers, market-data cache and request ledger, shared models and service contracts. |
| `src/MarketDeskAI.Core` | Navigation, view models, commands, settings and Windows DPAPI infrastructure. |
| `src/MarketDeskAI` | WPF views, ScottPlot charts, window and dependency injection. Views do not call HTTP or storage directly. |
| `src/MarketDeskAI.Tests` | Mocked HTTP, market-data workflow, navigation, settings, persistence, DPAPI, and dispatcher tests. |

Dependency direction is `MarketDeskAI -> Core -> Services`, with the app also referencing Services for dependency injection and Tests referencing each project. Core targets `net11.0`, while the app targets `net11.0-windows10.0.19041` for WPF. The DPAPI implementation is Windows-only. Ticker Search and Settings are implemented; other feature routes remain placeholders.

### Task execution and UI dispatch

`TaskRunner` provides awaitable APIs for synchronous background work, native asynchronous work, and UI-thread continuations. Core depends on `IUiDispatcher`; the WPF app registers `MarketDeskAI.Dispatching.UIDispatcher` against its application dispatcher. UI callbacks are awaited, so their completion and exceptions remain observable.

- Pass synchronous background work as the first delegate to `Execute`; async-void delegates and `Task`/`ValueTask` result types are rejected.
- Pass native async work as the first delegate to `ExecuteAsync`. The runner starts it on the thread pool so even work before its first await stays off the UI thread; it does not guarantee a particular thread after an await.
- Overloads with `uiContinuation` dispatch the continuation to the UI and pass it the work result when applicable. Synchronous UI callbacks can use an `Action` or `Action<TResult>` where supported; use a `Func<..., Task>` for asynchronous UI callbacks so their completion and exceptions are observed. Every `Execute` and `ExecuteAsync` overload requires a non-null work delegate.
- For UI-only work, use `ExecuteOnUIOnly` with a synchronous action or `ExecuteOnUIOnlyAsync` with an async callback, optionally accepting a cancellation token. Both return a task that completes after the UI callback finishes. The synchronous method rejects async callbacks rather than silently discarding their tasks; it discards any synchronous return value.
- Overloads with `onProgress` deliver progress on the UI. For work accepting a progress reporter, await each report with a fraction from 0 to 1, or `null` when progress is unknown; reports not delivered before the operation finishes are ignored. The overload accepting work without a reporter shows indeterminate progress before starting it.
- Cancellation tokens are passed to work and UI callbacks. Cancellation is cooperative after a delegate starts. Exceptions propagate through the returned Task; ViewModels should await it and handle failures in their existing command/state flow.

For example, a ViewModel can update UI-bound state after synchronous work:

```csharp
await _taskRunner.Execute(
    backgroundWork: token => BuildSnapshot(token),
    uiContinuation: (snapshot, _) =>
    {
        Snapshot = snapshot;
        return Task.CompletedTask;
    },
    cancellationToken);
```

For naturally asynchronous I/O, use the `ExecuteAsync(asyncWork: ..., uiContinuation: ...)` overload instead. The callback is entered on the WPF dispatcher and awaited; avoid `ConfigureAwait(false)` in UI callback code that must continue updating UI.

ViewModels that use `TaskRunner` group its input methods under `#region TaskRunner work and UI continuations` and orchestration under `#region TaskRunner calls`. Name work and UI methods distinctly, retain native async I/O, and keep synchronous ViewModels free of placeholder regions.

Credential data is encrypted with Windows DPAPI using the current-user scope and stored under `%LOCALAPPDATA%\MarketDeskAI\Credentials`. This protects secrets at rest for the current Windows user; it is not protection against malware or code running as that user.

## Phase 2 status

Phase 2 implementation is complete. The Release build and automated tests cover the market-data workflow, SQLite migration, TaskRunner, settings, and isolated WPF interactions using synthetic data. An offline WPF preview was inspected for the history charts.

An end-to-end interactive Windows smoke test and physical chart mouse interaction have not been fully verified. Marketstack authentication, actual response shapes, account entitlements, and provider quota have not been independently verified by the automated tests; no live request or user credential was used for this closeout.

## Current limitations

- Marketstack responses and account entitlements have not been independently verified by a live integration test. Provider response or plan changes may require updates.
- The local request count is not synchronized with Marketstack, and historical paging displays one page at a time.
- Dashboard, watchlists, portfolio, comparison, alerts, reference data, news, and assistant features remain placeholders.
