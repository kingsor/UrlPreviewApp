# Project updates

## 2026-12-15 — Fix NuGet vulnerability warnings (NU1903)

Branch: `fix/nuget-vulnerabilities` (from `dev`)

### Problem

The build reported `NU1903` warnings for `UrlPreviewApp.Client` and `UrlPreviewApp.Tests`:

> Package 'Microsoft.Extensions.Validation' 10.0.15 has a known high severity vulnerability,
> https://github.com/advisories/GHSA-rqwp-67g9-2w53

- Advisory: GHSA-rqwp-67g9-2w53 / CVE-2026-136568, an ASP.NET Core denial-of-service vulnerability.
- Affected versions: `>= 10.0.0, < 10.0.16` (also the `Microsoft.AspNetCore.App.Runtime.*` packages). The first fixed version is **10.0.16**.
- `Microsoft.Extensions.Validation` is not referenced directly. It comes in transitively through
  `Microsoft.AspNetCore.Components.WebAssembly` 10.0.15.

### Change

Bumped the ASP.NET Core packages from `10.0.15` to `10.0.16`:

| Project | Package |
|---|---|
| `src/UrlPreviewApp.Client/UrlPreviewApp.Client.csproj` | `Microsoft.AspNetCore.Components.WebAssembly` |
| `src/UrlPreviewApp/UrlPreviewApp.csproj` | `Microsoft.AspNetCore.Components.WebAssembly.Server` |
| `tests/UrlPreviewApp.Tests/UrlPreviewApp.Tests.csproj` | `Microsoft.AspNetCore.Mvc.Testing` |

No changes were needed for the runtime:

- The `Dockerfile` uses the floating tags `sdk:10.0` and `aspnet:10.0`, which pick up the latest patch.
- CI and deploy workflows use `DOTNET_VERSION: "10.0.x"`.
- The local machine already has the `Microsoft.AspNetCore.App` 10.0.16 runtime.

### Verification

- `dotnet list UrlPreviewApp.slnx package --vulnerable --include-transitive` finds no vulnerable packages.
- `dotnet build UrlPreviewApp.slnx` reports 0 warnings and 0 errors.
- `dotnet test --solution UrlPreviewApp.slnx` passes all 58 tests.

### Not done (out of scope)

These packages have newer versions, but none of the updates fixes a vulnerability, so they were left unchanged:
`MudBlazor` 9.12.0 → 9.15.0, `xunit.v3` 4.0.3 → 4.0.4, `xunit.runner.visualstudio` 4.0.1 → 4.0.2,
`Microsoft.NET.Test.Sdk` 18.12.0 → 18.13.0, `coverlet.collector` 10.1.0 → 10.1.1.
ASP.NET Core 11.0.x is available too, but moving to it would mean a .NET 11 migration.

## 2026-12-15 — Structured logging with Serilog

Branch: `feature/serilog` (from `dev`)

### Goal

Log to the console in every environment, and to Seq in Development. The production destination is not decided
yet, so adding one must not require code changes.

### Change

- **Packages** (server project only; the WebAssembly client is unchanged): `Serilog.AspNetCore` 10.0.0
  (matches .NET 10; it includes the Console sink and `Serilog.Settings.Configuration`) and `Serilog.Sinks.Seq` 9.2.0.
- **`Program.cs`**:
  - `builder.Services.AddSerilog((services, logger) => logger.ReadFrom.Configuration(...).ReadFrom.Services(services))`
    replaces the default logging providers. The logger belongs to the DI container, so it is flushed and
    disposed on shutdown. No static bootstrap logger is used, so several test hosts can start in one process.
  - `app.UseSerilogRequestLogging(...)` writes one event per request. `GetRequestLogLevel` gives `Error` to
    exceptions and 5xx responses, and `Verbose` to `/healthz` and static files (any path with an extension),
    which keeps App Platform health probes and WASM framework files out of the logs.
- **`appsettings.json`**: the `Logging` section is replaced by a `Serilog` section with the minimum levels
  (`Information`; `Microsoft.AspNetCore` and `System.Net.Http.HttpClient` at `Warning`), the Console sink,
  `FromLogContext` enrichment and an `Application = UrlPreviewApp` property (later replaced, see "Review of the configuration" below).
- **`appsettings.Development.json`**: adds the Seq sink (`http://localhost:5341`) and `Debug` level for the
  `UrlPreviewApp` namespace.
- Sinks are **named keys** under `Serilog:WriteTo`, not an array. With an array, .NET configuration merges by
  index, so the Development file would replace Console with Seq instead of adding it. A production sink
  can be added later through environment variables, e.g. `Serilog__WriteTo__<Name>__Name` and
  `Serilog__WriteTo__<Name>__Args__…`, as long as its package is referenced.
- **Tests**: `WebApplicationFactory` runs the app in `Development` by default, so the tests were sending logs
  to the local Seq. The new `tests/UrlPreviewApp.Tests/AppFactory.cs` runs endpoint tests in a `Testing`
  environment, and `MetadataEndpointTests` now uses it.
- **Docs**: README (new "Logging (Serilog)" section, with the `docker run` command for Seq), `deploy.md`
  (where production logs go and how to add a sink), `CLAUDE.md`.

### Verification

- `dotnet build` reports 0 warnings and 0 errors, and all 58 tests pass. No vulnerable packages were found.
- I ran the app in Development and in Production. Both logged to the console, and in Development the events
  also reached the local Seq (container `seq-server`, UI at http://localhost:8081). `/healthz` and `/app.css`
  requests did not appear in either.
- After a test run, Seq received no new events.

### Review of the configuration (after manual edits)

The `appsettings*.json` files were then edited by hand: a richer console template and theme, more enrichers
(`WithThreadId`, `WithProcessName`, `WithMachineName`, `WithEnvironmentName`, with the packages
`Serilog.Enrichers.Thread` 4.0.0, `Serilog.Enrichers.Process` 3.0.0 and `Serilog.Enrichers.Environment` 3.0.1),
`Debug` as the minimum level in Development, Seq at `http://127.0.0.1:5341`, and no `Application` property.
The review then changed:

- `WriteTo` is back to **named keys** (`Console`, `Seq`). The edits had turned it into an array, which only
  worked because Development repeated Console at index 0. `appsettings.Development.json` now contains only the Seq sink.
  The duplicated `Enrich` list was removed from it too: the base file already provides it.
- `outputTemplate`: `{Message:lj} {Exception}{NewLine}` became `{Message:lj}{NewLine}{Exception}`. The old one
  left a trailing space on every line and put stack traces on the same line as the message.
- The overrides `Microsoft.AspNetCore.Identity`, `Microsoft.EntityFrameworkCore*` and the duplicated
  `Microsoft.Hosting.Lifetime` were removed from Development. The app uses neither Identity nor EF Core.
- In Development `"Microsoft": "Information"` became `"Microsoft.AspNetCore": "Information"`. The broader key
  did not lower ASP.NET Core logs, because the more specific `Microsoft.AspNetCore: Warning` from
  `appsettings.json` still applied. Other `Microsoft.*` sources (e.g. `Microsoft.Extensions.Hosting`) now
  follow the `Debug` default. In practice they add only a few lines at startup.

Verification: build OK and all 58 tests pass. In Development the logs went to the console and to Seq (events carry
`ThreadId`, `ProcessName`, `MachineName`, `EnvironmentName`). In Production they went to the console only.
