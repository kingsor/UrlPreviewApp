# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
dotnet run --project src/UrlPreviewApp            # https://localhost:7110 (deep link: /?url=github.com)
dotnet build UrlPreviewApp.slnx
dotnet test --solution UrlPreviewApp.slnx
dotnet test --solution UrlPreviewApp.slnx --filter-class "*NetworkGuardTests"   # one class
dotnet test --solution UrlPreviewApp.slnx --filter-method "*UrlNormalizerTests.TryNormalize_AcceptsWebUrls"  # one test
dotnet build -p:UseLocalUrlPreviewParser=true      # build against ../UrlPreviewParser sources
```

.NET 10, solution file is `UrlPreviewApp.slnx`. UI components are **MudBlazor** (package referenced by the Client only; services registered in `AddUrlPreviewBrowserServices()`, CSS/JS linked in `App.razor`). Theme lives in `Client/Layout/AppTheme.cs` (light + dark palettes); the light/dark toggle is in `MainLayout.razor`, persisted by `ThemePreferenceStore` (localStorage; light when nothing is stored, the system preference is ignored). `src/UrlPreviewApp/wwwroot/app.css` holds only custom styling (platform previews, score ring, loader, small tweaks); its `:root` tokens alias `--mud-palette-*` so they follow the theme. There is no Node/Tailwind toolchain.

## UrlPreviewParser reference

`Directory.Build.props` switches how the server references the UrlPreviewParser library:
- `UseLocalUrlPreviewParser=false` (default): NuGet `UrlPreviewParser` `$(UrlPreviewParserVersion)` (1.1.0). CI and the Dockerfile rely on this.
- `true`: project reference to `..\UrlPreviewParser\src\UrlPreviewParser` (sibling repo).

## Branching

Branch from `dev` (`feature/…`, `fix/…`, `chore/…`) and open PRs against `dev` (squash). Releases are PRs `dev → main` (merge commit), which trigger `deploy.yml`; `ci.yml` checks PRs to `dev`/`main`. Never commit directly to `dev` or `main`. Details in README "Branching".

Versioning: `<Version>` in `Directory.Build.props` is the only source (informational version kept plain `X.Y.Z`); read it through `Client/AppVersion.cs` (`AppVersion.Current`), used by the footer, the default `PreviewOptions.UserAgent` and `/healthz` (`Endpoints/HealthEndpoint.cs`). A release PR to `main` must bump it (`ci.yml` job "Version check"); `deploy.yml` job "Tag & release" creates tag `vX.Y.Z` + GitHub Release after the deploy.

## Architecture

Blazor Web App, render mode **InteractiveWebAssembly with prerendering** (set on `Routes`/`HeadOutlet` in `src/UrlPreviewApp/Components/App.razor`).

- `src/UrlPreviewApp` — ASP.NET Core host. Exposes `GET /api/metadata?url=…` (`Endpoints/MetadataEndpoint.cs`). **The only project that references UrlPreviewParser** (keeps AngleSharp out of the WASM bundle) — never add that reference to the Client.
- `src/UrlPreviewApp.Client` — WASM UI (`Pages/`, `Components/`, `Layout/`), pure logic in `Logic/` (score, per-platform preview rules, HTML tag generator, URL normalization), and the API contracts in `Models/` (`PageMetadata`, `ApiError`, `MetadataLookupResult`).
- `tests/UrlPreviewApp.Tests` — xUnit; references only the server project (which pulls in the Client). `InternalsVisibleTo` is set on the server.

### Request flow / the `IPageMetadataProvider` split

`IPageMetadataProvider` (Client) has two implementations, registered per host:
- Browser: `MetadataApiClient` calls `api/metadata` over HTTP (`Client/Program.cs`).
- Server: `MetadataService` (`src/UrlPreviewApp/Services`) is used directly during prerendering and also backs the endpoint.

`MetadataService` → `UrlNormalizer.TryNormalize` → `UrlPreviewClient.GetPreviewAsync` → `MetadataMapper.Map` (flattens parser result, drops raw HTML) → `SiteProbe.ApplyAsync` (parallel HEAD/GET for robots.txt, sitemap.xml, /favicon.ico fallback). Exceptions are translated into user-facing messages + status codes (400 invalid/blocked, 502 upstream, 504 timeout, 500 other).

Browser-only services (`BrowserInterop` → `wwwroot/js/app.js` ES module, `RecentUrlsStore` → localStorage) are registered on **both** hosts via `AddUrlPreviewBrowserServices()` so prerendering can resolve them, but must only be called after the first interactive render (`OnAfterRenderAsync(firstRender)`), as `Pages/Home.razor` does.

### Conventions that span files

- JSON uses source-generated contexts (`Client/Models/AppJsonContext.cs`, trimming-safe for WASM). Any new type crossing the API or localStorage must be added as `[JsonSerializable]` there; the server registers the context via `ConfigureHttpJsonOptions` in `Program.cs`.
- Platform previews are data-driven: one `PlatformPreview` component + `PlatformThemes.All` in `Logic/Platforms.cs` (layout, line clamps, site-label source, `PreferTwitterTags`) with colors in CSS classes `preview--<platform>`. Add a platform by extending the `Platform` enum, `PlatformThemes.All`, and the CSS — not by adding a component.
- Links taken from analyzed pages are rendered as `<a>` only if `UrlNormalizer.IsHttpUrl`.

### Security (server)

- SSRF guard: the named `HttpClient` (`MetadataService.HttpClientName` = "preview") uses `NetworkGuard.ConnectAsync` as `SocketsHttpHandler.ConnectCallback`, checking the resolved IP on every connection including redirects; proxy disabled, max 5 redirects. `NetworkGuard.IsPublic` holds the blocked ranges. All outbound fetches to analyzed sites must go through this client.
- Fixed-window rate limit per client IP on `/api/metadata` (policy `MetadataEndpoint.RateLimitPolicy`).
- Config section `Preview` → `PreviewOptions` (timeouts, `MaxContentBytes`, `RequestsPerMinute`, `UserAgent`). `AllowPrivateNetworks=true` disables the SSRF guard — local debugging only.

### Logging (server)

Serilog (`AddSerilog` + `ReadFrom.Configuration` in `Program.cs`), server only, never in the Client. Sinks are named keys under `Serilog:WriteTo` (not an array, so environments add sinks instead of replacing them): Console in `appsettings.json`, Seq (`http://127.0.0.1:5341`) in `appsettings.Development.json`. Keep `WriteTo` as an object: with an array, configuration merges by index and Development would overwrite Console. Enrichers (`WithThreadId`, `WithProcessName`, `WithMachineName`, `WithEnvironmentName`) need their `Serilog.Enrichers.*` packages. `UseSerilogRequestLogging` drops `/healthz` and static files (paths with an extension) by logging them at Verbose.

### Tests

- `LogicTests.cs`: Client logic and JSON contract round-trip.
- `ServerTests.cs`: `MetadataMapper`, `NetworkGuard.IsPublic`, `MetadataService` with a stubbed `HttpMessageHandler`/`IHttpClientFactory` (no network), and endpoint tests via `AppFactory` (a `WebApplicationFactory<Program>` in the `Testing` environment, so no Seq) (`Program` is exposed with `public partial class Program`).
