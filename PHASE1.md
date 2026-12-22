# Phase 1: app foundation and test seams

**Status:** Implementation, build, and automated tests complete on 2026-12-22. **Interactive GUI smoke remains partial** because the available UI Automation check could not locate the Watchlists navigation control by name.

**Scope:** Runnable .NET 11 WPF foundation only. No Marketstack, AI-provider, or other HTTP integration is included.

## Phase 1 implementation

| Planned element | Implemented | Evidence / boundary |
|---|---|---|
| SDK-style .NET 11 solution and project separation | Yes | `MarketDeskAI.sln` includes Services, Core, MarketDeskAI, and Tests; Tests resides at `src/MarketDeskAI.Tests`. Services targets `net11.0` with no project/package dependencies. Core targets `net11.0`, references Services, and owns the Windows DPAPI package; MarketDeskAI targets `net11.0-windows10.0.19041` for WPF. |
| Services boundary | Yes | `MarketDeskAI.Services` is the framework-independent shared model/service-contract boundary for market/business types and rules, not UI or infrastructure. It currently contains settings and navigation definitions and has no project/package dependencies; Core depends on Services, not the reverse. |
| Startup dependency injection | Yes | WPF `App.OnStartup` composes `IHost` and registers settings, credential, navigation, page factory, shell, main window, the app-level `MarketDeskAI.Dispatching.UIDispatcher`, and `TaskRunner`. |
| MVVM navigation and shell | Yes | Core-layer `NavigationService`, `ShellViewModel`, page factory, and command-based WPF shell. Saved startup page selection is loaded on startup. |
| Eleven planned views | Yes | Dashboard, Market Overview, Ticker Search, Watchlists, Portfolio, Compare, Alerts, News & Events, AI Assistant, Data Sources, and Settings each resolve to a dedicated ViewModel and WPF View type. The ten feature routes reuse a shared placeholder layout; Settings has local preference controls. |
| Shared loading/empty/error states | Yes | `PageStateViewModel` has explicit states; WPF `PageStateView` renders a shared state/message area and loading indicator. |
| Settings persistence | Yes | `ISettingsStore` and atomic JSON file persistence; sample mode defaults on and startup view is configurable. |
| Secure credential-storage abstraction | Yes | `ICredentialStore` interface plus Windows DPAPI CurrentUser implementation in `MarketDeskAI.Core/Infrastructure/Security`. The Windows-only implementation is annotated accordingly and uses `System.Security.Cryptography.ProtectedData`; tests use only a synthetic test string. |
| Awaitable background work and UI dispatch | Yes | `TaskRunner` in Core distinguishes synchronous thread-pool work from native async delegates and awaits `IUiDispatcher` continuations. The app-level `UIDispatcher` adapter uses the app's dispatcher; focused tests verify thread affinity, await behavior, exceptions, and cancellation. |
| Offline/sample-friendly startup | Yes | Startup is configured without network access or credentials, defaults to sample mode, and placeholder pages explicitly indicate later-phase content. No fabricated market quotes are shown. |
| Tests | Yes | `src/MarketDeskAI.Tests` covers one-to-one catalog route/ViewModel mappings, compiled WPF View template mappings, navigation, shell startup, page state, settings load/save, JSON persistence, DPAPI, and TaskRunner dispatch behavior. |
| Presentation, Core, and Services boundaries | Yes | MarketDeskAI is the WPF presentation/startup project and references Core. Core contains use cases, view models, interfaces, and an `Infrastructure` folder for persistence/DPAPI; it depends on Services. Services is independent of UI and infrastructure. Views bind to view models and commands. |
| README and Windows run instructions | Yes | Root README documents requirements, build/test/run commands, project responsibilities, and known limitations. |

The TaskRunner adaptation is documented in the README, including the read-only review of the supplied support source, API contracts, cancellation/exception behavior, and a ViewModel integration example. No placeholder product feature was added to consume the runner.

## Validation evidence

- Toolchain rechecked: .NET SDK **11.0.101**, .NET/Windows Desktop runtime **11.0.1**.
- `dotnet build .\MarketDeskAI.sln --nologo --verbosity minimal` — **succeeded**, 0 warnings, 0 errors.
- `dotnet test .\MarketDeskAI.sln --nologo --verbosity minimal` — **passed**, 18 passed, 0 failed, 0 skipped.
- `dotnet format .\MarketDeskAI.sln --verify-no-changes --no-restore` — passed.
- `git diff --check` — passed.
- **Bounded GUI launch:** `dotnet run --project .\src\MarketDeskAI\MarketDeskAI.csproj` launched the WPF app; the `MarketDeskAI` main window and non-zero window handle were observed. The first invocation was rejected before startup because its project path was malformed; the corrected documented command launched successfully.
- UI Automation reached the window but did not find a descendant Button with the accessible name `Watchlists`; navigation to that page and inspection of Settings controls therefore could not be verified in the GUI. No visual/manual smoke coverage is claimed.
- The window was closed with the UI Automation window-close pattern. Both the app and `dotnet run` launcher processes were confirmed exited; no `MarketDeskAI` process remains. The settings Save action was not invoked.

## Known limitations and next phase boundary

- The page list is navigation scaffolding; market data, portfolio calculations, alerts, charts, AI, news, and provider setup remain future work.
- The application startup is verified, and automated shell/navigation/settings tests pass; interactive navigation/settings behavior remains unverified because UI Automation did not locate the named navigation control.
- Marketstack plan and listed entitlements are user-reported from the dashboard, as documented in Phase 0. No API key was shared; no live request, runtime authentication, quota check, or independent endpoint-entitlement test was performed.
- DPAPI credentials are bound to the current Windows user. The store is implemented and exercised with a synthetic value, but there is no provider-key settings form yet.
- Visual Studio IDE compatibility with .NET 11 was not confirmed; the documented .NET CLI build is the validated path.
- Phase 1 creates the layering and test seams for the next checkpoint. It does not claim production readiness or real market data.
