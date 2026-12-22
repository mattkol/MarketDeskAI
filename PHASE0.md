# Phase 0: readiness and compatibility

**Checked/rechecked:** 2026-12-22

**Readiness:** **Phase 0 complete.** The disposable .NET 11 WPF compatibility prototype built successfully and its project directory was removed after validation; its findings and historical build results remain recorded here. The user confirmed the Marketstack Free plan and applicable listed entitlements in their dashboard. No API key was shared and no live request or independent API entitlement test was performed. The prototype contained no API keys or provider calls.

## Local Windows/.NET readiness

- Windows 10.0.22000, x64.
- Installed SDKs include 2.1.818, 3.1.426, 5.0.408, 6.0.100, 6.0.136, 6.0.400-preview, 8.0.428, and **11.0.101**. The active SDK is 11.0.101 (MSBuild 18.12.4).
- Installed .NET 11 runtime and Windows Desktop runtime are 11.0.1. Microsoft lists .NET 11.0.1 as the current STS patch as of this check.
- Visual Studio Community 2022 is installed as version 17.0.31919.166. The Visual Studio Desktop workload and MSBuild component are present, including `MSBuild\Current\Bin\MSBuild.exe`. This confirms WPF tooling exists, not that this Visual Studio version is compatible with .NET 11.
- The command-line .NET 11 SDK and Windows Desktop reference/runtime are present; the historical prototype build recorded below verified WPF compilation. Visual Studio is an older installation; its IDE compatibility with .NET 11 was not confirmed. Continue using the .NET 11 CLI unless/until the IDE is verified or updated.

## Chart and AI package findings

NuGet stable versions and package target frameworks were checked on the date above. A target framework entry is package compatibility evidence, not proof of a successful .NET 11 build.

| Area | Package/version | Observed target frameworks and finding |
|---|---|---|
| WPF chart | `ScottPlot.WPF` 5.1.59 | NuGet package metadata includes `net8.0-windows7.0` and `net10.0-windows7.0` assets. Official WPF quickstart shows the WPF control and plotting API; its finance cookbook includes OHLC and candlestick plots. **Recommended** for an initial WPF chart implementation: smallest direct WPF path and native finance plot types. Its `SkiaSharp.Views.WPF` dependency includes a `net8.0-windows10.0.19041` asset. |
| Alternative chart | `LiveChartsCore.SkiaSharpView.WPF` 2.2.0 | Metadata includes `net8.0-windows7.0` and `net8.0-windows10.0.19041` assets. It is also a viable WPF option, but the inspected package has no .NET 10/11-specific WPF asset. |
| AI abstraction | `Microsoft.Extensions.AI` 11.1.0 | Package metadata includes `net8.0`, `net10.0`, and `net11.0` assets. |
| OpenAI-compatible provider | `Microsoft.Extensions.AI.OpenAI` 11.1.0 | Metadata includes `net8.0`, `net10.0`, and `net11.0` assets; depends on `Microsoft.Extensions.AI.Abstractions` 11.1.0 and OpenAI 2.15.0. |
| Ollama | `OllamaSharp` 5.5.7 | Metadata includes `net8.0`, `net10.0`, and `net11.0` assets and depends on `Microsoft.Extensions.AI` / abstractions 11.1.0. Prefer this over `Microsoft.Extensions.AI.Ollama`, which NuGet marks deprecated and directs users to OllamaSharp. |
| OpenRouter | No separate .NET provider selected | OpenRouter's quickstart documents `https://openrouter.ai/api/v1`; its API supports an OpenAI-style client route. The OpenAI adapter plus a configurable OpenRouter endpoint is a plausible integration path, not a first-party .NET provider claim. No network request or authenticated integration was tested. |

### Disposable build prototype and historical build evidence

The disposable WPF prototype used ScottPlot with five hard-coded **synthetic** points. It referenced ScottPlot 5.1.59, Microsoft.Extensions.AI 11.1.0, Microsoft.Extensions.AI.OpenAI 11.1.0, and OllamaSharp 5.5.7 to exercise package restore and compilation together. It targeted `net11.0-windows10.0.19041` because the transitive `SkiaSharp.Views.WPF` package's WPF assets require that Windows platform baseline. It made no provider calls, read no credentials, and was not production application code.

**Prototype lifecycle:** the project directory was removed after validation at the user's request. The current solution does not contain the prototype; this document preserves the package findings and historical build evidence. The WPF executable was not launched.

The first build using the generic `net8.0-windows` target restored the `SkiaSharp.Views.WPF` dependency from its .NET Framework fallback and emitted `NU1701`. Declaring the dependency's actual Windows 10.0.19041 platform minimum selected its WPF asset. The prototype was then retargeted to `net11.0-windows10.0.19041`; historical build results are below.

**.NET 8 baseline build:** the historical build succeeded with 0 errors. After correcting the Windows target version, `NU1701` was eliminated. One `CS9057` warning remained because OllamaSharp's source-generator analyzer targeted a newer Roslyn version than the .NET 8 compiler.

**.NET 11 build:** the historical build succeeded for `net11.0-windows10.0.19041` with 0 warnings and 0 errors. This verified package restore and WPF compilation on the installed .NET 11 SDK.

## Marketstack Free Plan and account gate

The public pricing page currently lists Free at **$0**, with **100 requests/month**, end-of-day data, **1 year / up to 12 months** of history, splits and dividends, ticker information, exchange information, currencies/time zones, HTTPS, **non-commercial use only**, and no support. It does not list intraday data for Free. The public page lists Basic at $9.99/month or $8.99/month when billed yearly, with 10,000 requests/month, 10 years of history, US IEX intraday data, and commercial use. Prices and terms can change; recheck the account and pricing page before relying on them.

Use the current **v2** API documentation (`https://api.marketstack.com/v2/`). Marketstack marks v1 legacy and says it was to be deprecated for use after 2025-06-30; v2 is the recommended version. Public docs describe endpoints and request parameters, but do not reveal this user's subscription, key, or account-level endpoint entitlements.

**User-reported dashboard confirmation:** the account is on the Free plan, and the user confirmed access to all listed Free entitlements: end-of-day/history, ticker information, exchange information, currencies/time zones, and splits/dividends. This is account information reported by the user, not independently verified by an API request.

**User-confirmed scope:** the project is to showcase WPF functionality and will remain non-commercial, consistent with the Free Plan's published non-commercial-use condition.

**Verification limitation:** no Marketstack API key was shared, no credentials were requested or used, and no live API request was made. Runtime authentication, actual response shape, remaining quota, and API-level entitlement are therefore not independently tested. Use the user-reported plan/entitlements as Phase 0 planning evidence; perform a live integration test later only with user-authorized credentials.

## Local credential storage

- Prefer a Windows Credential Manager generic credential for a desktop app secret; `CredWriteW` associates the stored credential with the current user's credential set.
- If an encrypted local settings file is required, use Windows DPAPI through `ProtectedData` with `DataProtectionScope.CurrentUser`, keep the file ACL restricted to that user, and never store the plaintext key in source, logs, URLs emitted to diagnostics, or checked-in settings.
- DPAPI CurrentUser binds decryption to that user's logon (normally on the same machine); it does not protect a secret from malware or code running as that user. A desktop API key is recoverable by the local app/user and is not a server-side secret.
- No credential-storage implementation was added in Phase 0.

## Phase 0 exit

- **Complete:** .NET 11 CLI toolchain rechecked, and the disposable WPF/package compatibility prototype built with 0 warnings and 0 errors before its source directory was removed.
- **Complete:** chart recommendation, package compatibility evidence, provider plan constraints, credential-storage approach, and user-reported Marketstack plan/entitlements documented.
- **Transparent limitation:** no authenticated/live Marketstack request was attempted. If the team later uses Visual Studio rather than the verified CLI build, confirm the installed IDE's .NET 11 support before relying on IDE builds.

## Sources

- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [ScottPlot.WPF on NuGet](https://www.nuget.org/packages/ScottPlot.WPF/5.1.59), [WPF quickstart](https://scottplot.net/quickstart/wpf/), and [financial chart cookbook](https://scottplot.net/cookbook/5/Finance/)
- [LiveCharts WPF on NuGet](https://www.nuget.org/packages/LiveChartsCore.SkiaSharpView.WPF/2.2.0)
- [Microsoft.Extensions.AI on NuGet](https://www.nuget.org/packages/Microsoft.Extensions.AI/11.1.0), [Microsoft.Extensions.AI.OpenAI on NuGet](https://www.nuget.org/packages/Microsoft.Extensions.AI.OpenAI/11.1.0), and [.NET AI overview](https://learn.microsoft.com/en-us/dotnet/ai/overview)
- [OllamaSharp on NuGet](https://www.nuget.org/packages/OllamaSharp/5.5.7), [OllamaSharp repository](https://github.com/awaescher/OllamaSharp), and [deprecated Microsoft.Extensions.AI.Ollama package](https://www.nuget.org/packages/Microsoft.Extensions.AI.Ollama)
- [OpenRouter quickstart](https://openrouter.ai/docs/quickstart)
- [Marketstack pricing](https://marketstack.com/pricing), [v2 quickstart](https://docs.apilayer.com/marketstack/docs/quickstart-guide), [v2 API documentation](https://docs.apilayer.com/marketstack/docs/marketstack-api-v2-v-2-0-0), and [legacy v1 documentation](https://docs.apilayer.com/marketstack/docs/api-endpoints-v1)
- [Windows Credential Manager `CredWriteW`](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-credwritew) and [DPAPI `CryptProtectData`](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)
