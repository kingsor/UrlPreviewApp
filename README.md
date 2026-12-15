# UrlPreviewApp

See how your links appear on social platforms (Telegram, Discord, Slack, X, Facebook, LinkedIn,
WhatsApp), with a metadata quality score and Open Graph / X Card / image inspection.

A .NET 10 Blazor WebAssembly port of [linkpreview](https://github.com/KartikLabhshetwar/linkpreview),
built on the [UrlPreviewParser](https://github.com/kingsor/UrlPreviewParser) library.

**Live app: https://urlpreview.neetpiq.com** (e.g. [https://urlpreview.neetpiq.com/?url=github.com](https://urlpreview.neetpiq.com/?url=github.com))

## Run

```bash
dotnet run --project src/UrlPreviewApp
```

Open https://localhost:7110. Deep links work too: `https://localhost:7110/?url=github.com`.

```bash
dotnet test --solution UrlPreviewApp.slnx
```

## Architecture

Blazor Web App, render mode **Interactive WebAssembly** (with prerendering).

| Project | Role |
|---|---|
| `src/UrlPreviewApp` | ASP.NET Core host: `GET /api/metadata?url=…`, anti-SSRF HTTP client, rate limiting. The only project that references **UrlPreviewParser**. |
| `src/UrlPreviewApp.Client` | WebAssembly UI (pages, components, JS interop) and pure logic: score, per-platform preview rules, HTML tag generator, URL normalization. Also holds the API contracts (`PageMetadata`, `ApiError`). |
| `tests/UrlPreviewApp.Tests` | xUnit: logic, mapper, service (stubbed HTTP), endpoint (`WebApplicationFactory`). |

A browser cannot download third-party pages (CORS), so scraping happens on the server:
`MetadataService` calls `UrlPreviewClient.GetPreviewAsync`, `MetadataMapper` flattens the result
(without the raw HTML), and `SiteProbe` checks `robots.txt`, `sitemap.xml` and the `/favicon.ico` fallback.
AngleSharp therefore never reaches the WebAssembly bundle.

### Security

- **SSRF**: the outgoing `HttpClient` uses `NetworkGuard.ConnectAsync` as `SocketsHttpHandler.ConnectCallback`.
  It resolves DNS and connects only to public IPs (loopback, private, link-local/cloud metadata, CGNAT,
  ULA, multicast… are refused), for every connection including redirects. The proxy is disabled.
- Timeouts, a maximum body size and a maximum of 5 redirects.
- Fixed-window rate limit per client IP on `/api/metadata`.
- Links taken from the analyzed page are rendered as `<a>` only when they are `http(s)`.

## Configuration (`appsettings.json`, section `Preview`)

| Key | Default | |
|---|---|---|
| `AllowPrivateNetworks` | `false` | `true` disables the SSRF guard. Never enable it on a deployed instance. |
| `TimeoutSeconds` | `15` | Page fetch timeout. |
| `MaxContentBytes` | `5242880` | Bytes read from a page (metadata is in `<head>`). |
| `SiteChecksTimeoutSeconds` | `5` | robots.txt / sitemap.xml / favicon.ico checks. |
| `RequestsPerMinute` | `30` | Rate limit per client IP. |
| `UserAgent` | `Mozilla/5.0 (compatible; UrlPreviewApp/1.0; …)` | Sent to analyzed sites. |

## Logging (Serilog)

The server logs through [Serilog](https://serilog.net/), configured entirely in the `Serilog` section of
`appsettings*.json` (the WebAssembly client keeps the default browser-console logging).

| Environment | Sinks |
|---|---|
| all | Console |
| Development | Console + [Seq](https://datalust.co/seq) at `http://127.0.0.1:5341` |

Events are enriched with `ThreadId`, `ProcessName`, `MachineName` and `EnvironmentName` (packages `Serilog.Enrichers.*`). The minimum level is `Information` (`Debug` in Development).

Sinks are configured as named keys (`Serilog:WriteTo:<name>`), not as an array, so each environment can add
a sink without replacing the others. To add one in production, reference its package and set it with
environment variables, e.g. `Serilog__WriteTo__Seq__Name=Seq` and `Serilog__WriteTo__Seq__Args__serverUrl=…`.

Run Seq locally with Docker; the UI is at http://localhost:8081:

```bash
docker run -d --name seq -e ACCEPT_EULA=Y -e SEQ_FIRSTRUN_NOAUTHENTICATION=true -p 5341:5341 -p 8081:80 datalust/seq
```

`UseSerilogRequestLogging` writes one event per request. Health probes (`/healthz`) and static files are
logged at `Verbose`, below the minimum level, so they are left out. Endpoint tests run in the `Testing`
environment (`tests/UrlPreviewApp.Tests/AppFactory.cs`), so they do not send logs to Seq.

## UrlPreviewParser: local sources or NuGet

`Directory.Build.props` selects how the library is referenced:

- `UseLocalUrlPreviewParser=false` (default): `PackageReference` to the NuGet package `UrlPreviewParser`
  `$(UrlPreviewParserVersion)` (1.1.0 is required: new typed tags, URL resolution, options).
  CI and the Docker image use this, so the sibling repo is not needed.
- `UseLocalUrlPreviewParser=true`: project reference to `..\UrlPreviewParser\src\UrlPreviewParser`
  (sibling repo), to work on the library and the app together.

```bash
dotnet build -p:UseLocalUrlPreviewParser=true
```

## Deploy

Every push to `main` is built and tested by GitHub Actions and, if the tests pass, deployed to
DigitalOcean App Platform (Docker image from `Dockerfile`, app spec in `.do/app.yaml`) at
https://urlpreview.neetpiq.com. Setup and troubleshooting: [deploy.md](deploy.md) (Italian).

## Branching

```
feature/xyz ──PR (squash)──▶ dev ──PR "Release vX.Y.Z" (merge commit)──▶ main ──▶ deploy
hotfix/xyz  ──PR──────────────────────────────────────────────────────▶ main ──▶ merge main into dev
```

- Work happens on short-lived branches cut from `dev` (`feature/…`, `fix/…`, `chore/…`), merged into
  `dev` with a **squash** PR. No direct commits to `dev` or `main`.
- A release is a PR `dev → main` merged with a **merge commit** (not squash, so `dev` and `main` don't
  diverge); optionally tag it `vX.Y.Z`. Merging it triggers the deploy.
- Urgent fixes: branch from `main`, PR into `main`, then merge `main` back into `dev`.
- `ci.yml` builds and tests every PR to `dev`/`main` and every push to `dev`; `deploy.yml` runs only on `main`.

### Releasing

The app version lives in one place: `<Version>` in `Directory.Build.props` (shown in the footer,
sent in the User-Agent, returned by `/healthz` as `{"status":"Healthy","version":"X.Y.Z"}`).

1. Bump `<Version>` on `dev` (in a feature PR, or a `chore/release-X.Y.Z` PR).
2. Open the PR `dev → main`. The **Version check** job fails if the version is not higher than the latest
   `vX.Y.Z` tag, and comments on the PR with the tag the release will get.
3. Merge it (merge commit). After a successful deploy, `deploy.yml` tags the commit `vX.Y.Z` and publishes
   a GitHub Release with notes generated from the merged PRs.

## Differences from the original

- Previews: one parametric component (`PlatformPreview` + `PlatformThemes`) instead of seven copies;
  X prefers `twitter:*` tags and shows the domain.
- Keyboard shortcuts no longer block typing: `/` focuses the input only outside text fields, `Escape` clears.
  The number keys and `Ctrl+R` are no longer intercepted.
- The Raw HTML tab rebuilds tags from the real `<head>` (`property=` kept, no duplicates).
- Image dimensions: green = exact, yellow = same aspect ratio, red = different.
- Error messages report the real cause (HTTP status, timeout, blocked address).
- No analytics script and no GitHub star counter.
- Styling: plain CSS with the original dark theme tokens (no Tailwind/Node toolchain).

## License and credits

- UI and features ported from [linkpreview](https://github.com/KartikLabhshetwar/linkpreview),
  MIT License, Copyright (c) 2026 Kartik Labhshetwar. The loader animation comes from that project; the logo (`wwwroot/logo.png`) is the UrlPreviewParser package icon.
- Icons: [Lucide](https://lucide.dev), ISC License.

```
MIT License

Copyright (c) 2026 Kartik Labhshetwar

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
