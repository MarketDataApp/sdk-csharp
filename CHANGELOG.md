# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- A 204, which the API sends when its cache cannot serve a request in `Mode.Cached`, now gives
  `IsNoData` = `true` and empty `Values`, as a 404 does, with `StatusCode` = 204 so a caller can
  tell a cache miss, worth a live request, from data that does not exist. Before, every JSON
  method threw `ParseException` ("invalid JSON"), and `GetQuotesAsync` lost the contracts that
  did have data. The `*CsvAsync` methods already returned an empty `Csv`.

## [1.2.0] - 2026-11-30

### Added

- `PricingModel` enum (Bsm, Bjs, Crr, Baw, Default) selecting the pricing model for iv and greeks on a historical options request (API release 3.0.0). `Default` sends `model=default`, the API's default models, the same as omitting the model.
- `OptionsChainRequest.Model`, `OptionsQuoteRequest.Model`, and `OptionsQuotesRequest.Model`: the API's new `model` parameter. Omitting it applies the broker-convention default (API release 3.0.0).

### Fixed

- `GetEarningsAsync` and `GetEarningsCsvAsync` with `Countback` and no `To` now send
  today's US/Eastern date as `to`, so they return the latest reports up to today. Before,
  the API applied the countback to its default window, which starts today, and returned
  only upcoming reports. A request without `Countback` is unchanged; to list upcoming
  reports, leave `Countback` unset.
- The XML docs of `StockEarning.ReportTime` list the values the API sends: `"before open"`,
  `"after close"`, `"during market hours"`, or `null`.
- The `*CsvAsync` methods no longer return the API's no-data answers or its 404 error tables
  as data. The CSV empty answer (`0` over `""`, or `""` alone with headers off) and any 404,
  including the `s,errmsg` error table, now give `IsNoData` = `true` and an empty `Csv`, as
  the JSON form of the same request does, and `SaveToFile(".csv")` writes an empty file.
  Before, they came back as the CSV text, and with headers off the empty answer threw a raw
  `InvalidOperationException`. A leading byte order mark is removed from `Csv`; `RawBody`
  keeps the body as the API sent it. (#144)
- The chunked `GetCandlesCsvAsync` merge leaves out parts with no data, so they add no rows
  and never become the header row, and removes a leading byte order mark from each part. The
  composite `IsNoData` and status count only the parts with data. (#144)

## [1.1.0] - 2026-11-27

### Added

- `ExpirationFilter.DteExpression` and `ExpirationFilter.ForDteExpression(string)`, for the string forms the API now accepts for `dte` on `GET /v1/options/chain/{underlying}/` (API release 2.0.0): comma-separated lists, closed ranges, and comparisons. `ExpirationFilter.ForDte(int)` works as before.

### Changed

- Only `MARKETDATA_`-prefixed process environment variables are read into
  configuration, instead of the whole machine environment. Which settings are picked
  up does not change: `FromConfiguration` has always read only the documented
  `MARKETDATA_*` keys. This drops the `Microsoft.Extensions.Configuration.EnvironmentVariables`
  dependency and keeps unrelated environment values out of the in-memory configuration.
  Contributed by [@omidkrad](https://github.com/omidkrad).
- The `Microsoft.Extensions.*` package dependencies move from 10.0.11 to 10.0.15. A
  project that references one of them directly at a lower version gets NuGet's
  package-downgrade error (NU1605) and needs to raise that reference.

### Fixed

- A date the API sends without a time (`2026-09-21`) now reads as midnight
  America/New_York of that day. It was read as UTC midnight, so it came back as 20:00 or
  19:00 of the day before. That hit `GetExpirationsAsync` on the default date format,
  where the API sends expirations as dates, and, under `DateFormat.Timestamp`, the `Time`
  of stock and fund candles of a day or longer, the `Date`, `ReportDate` and `Updated` of
  an earning, the `PublicationDate` and `Updated` of the news, and the market status
  `Date`. Datetimes with an offset (`2026-09-21 14:46:05 -04:00`) and Unix timestamps read
  as before. (#111)

## [1.0.0] - 2026-08-21

First stable release of the C#/.NET SDK. The public API is covered by semantic
versioning from this version on: no breaking change ships without a major version bump.

Compliance work performed on the C#/.NET SDK after its donation by Omid Rad
(Exceptal) to Market Data. Changes are grouped by type and reference the
MarketData.app SDK requirements sections they satisfy.

### Added

- Real XML documentation across the entire endpoint surface (59 public methods on the
  five API classes): summaries, per-parameter docs, returns, the exceptions each method
  can actually throw, a usage example per endpoint, and the canonical docs-site URL as
  `<seealso href>`. Enforced in CI by a reflection test over the generated
  `MarketDataApp.xml` (guarding content, where CS1591 only guarantees presence) plus a
  live check that every canonical URL responds. (#21)
- `AddMarketDataClient` service-collection extensions
  (`Microsoft.Extensions.DependencyInjection`) registering `MarketDataClient` as a
  singleton over an `IHttpClientFactory`-managed HttpClient.
- `MarketDataClient.CreateAsync(httpClient, options?, cancellationToken)` async
  factory: when a token is present and `ValidateTokenOnStartup` is enabled
  (default), it awaits `GET /user/` to fail fast on a bad token
  (`AuthenticationException`) and to seed the rate-limit snapshot. Demo mode and
  opt-out skip the call. (§§5, 8.1)
- `SupportInfo` property that renders the mandated
  `--- MARKET DATA SUPPORT INFO ---` block: snake_case labels in spec order
  (`request_id`, `request_url`, `status_code`, `timestamp`, `message`,
  `exception_type`), column-aligned, with a `(none)` fallback. (§6.3)
- `AddMarketDataCanonicalConsole()` logging-builder extension +
  `MarketDataConsoleFormatter` producing the canonical
  `{timestamp} - {logger_name} - {level} - {message}` log line (opt-in). (§7)
- `IsJson` / `IsCsv` / `IsHtml` format-detection flags on every response via the
  `IMarketDataResponse` contract (typed JSON, `CsvResponse`, `HtmlResponse`).
  (§11.6)
- Concise `ToString()` summaries on response wrappers (type, item count, HTTP
  status, no-data marker) and primary data records — no raw payload dumps.
  (§11.6)
- Extension-aware `SaveToFile` / `SaveToFileAsync` that select content by file
  extension (`.json` / `.csv` / `.html`, falling back to the raw body) and
  return the written path. (§11.6)
- Configuration cascade: client-level defaults (`DefaultDateFormat`, `Mode`,
  `Columns`, `AddHeaders`, `Human`, `MinimumLogLevel`, `OutputFormat`) merge into
  per-method parameters (method wins), plus new `MARKETDATA_*` formatting and
  diagnostics environment variables: `MARKETDATA_DATE_FORMAT`, `MARKETDATA_MODE`,
  `MARKETDATA_COLUMNS`, `MARKETDATA_ADD_HEADERS`, `MARKETDATA_USE_HUMAN_READABLE`,
  `MARKETDATA_LOGGING_LEVEL`, and `MARKETDATA_OUTPUT_FORMAT`. (§4)
- Cached `/status/` retry gate: before retrying a server error the SDK consults a
  per-service status snapshot (270s refresh / 300s validity); an `OFFLINE`
  service fails immediately instead of retrying. (§9.5)
- `IDisposable` on `MarketDataClient` and `ApiClient` (disposes the concurrency
  semaphore; never the caller-owned `HttpClient`). (§1)
- Packaging: git-tag-driven versioning via MinVer, deterministic builds,
  symbol package (`.snupkg`), Source Link (CI), package validation, and NuGet
  metadata (README, license, repository/project URLs). (§15)
- Continuous integration: cross-OS unit-test matrix (ubuntu, windows, macOS), a
  line + branch coverage gate, a coverage-report artifact, and live integration
  tests wired to run on pull requests and releases. (§13)
- CI/CD supply-chain and cost hardening, mirroring the sibling MarketData SDKs:
  Dependabot (`github-actions` + `nuget`, weekly) with an auto-merge workflow for
  semver-minor/patch bumps; least-privilege `permissions: contents: read` and a
  PR-only cancel concurrency group on CI; a Codecov coverage upload (opencover)
  plus CI/coverage README badges; OIDC Trusted Publishing to NuGet.org
  (`NuGet/login`, no long-lived API key) with SLSA build-provenance attestation
  of the `.nupkg`/`.snupkg` before push; a release-triggered changelog-update
  automation; and a PR-vs-post-merge matrix split (PRs build ubuntu-only, main /
  releases run the full OS matrix) that keeps the 100% coverage gate and PR
  integration tests on every run.
- This `CHANGELOG.md`.

### Changed

- Logs and telemetry now include the full request URL, query string included (via the
  `url.full` activity tag and the request/response log lines), matching the URL already
  reported on exceptions. The API token is never placed in the URL — it is sent only as
  an `Authorization: Bearer` header and is redacted (last-4) wherever logged — so no
  credential is exposed.
- `AddMarketDataClient` now auto-wires the container's `ILogger<MarketDataClient>`
  into the SDK when the application has logging configured, so SDK logs flow
  automatically in DI apps without extra wiring. An explicitly supplied
  `MarketDataClientOptions.Logger` is respected and never overridden, and the
  client still constructs silently when no logging is registered. Pairs with
  `AddMarketDataCanonicalConsole()`. (§7)
- Request timeout is fixed at 99 seconds and is no longer configurable. (§10)
- `MaxConcurrentRequests` is validated and capped to the range 1–50. (§12)
- Automatic retries now apply only to HTTP 501–599 server errors and transient
  network failures; other responses are not retried.
- `request_id` is read from the `cf-ray` response header first, then falls back
  to `x-request-id`. (§6.2)
- Support-info and diagnostic timestamps are rendered in US/Eastern time.
- `SupportInfo` is now a property, replacing the previous `GetSupportInfo()`
  method. (§6.3)
- Package version is no longer a hardcoded `<Version>` literal; it is derived
  from git tags at build time (with a `0.0.0-alpha.0.N` pre-release fallback for
  untagged local/dev builds). (§15)

### Removed

- Configurable `Timeout` option and the `MARKETDATA_TIMEOUT` environment variable
  (timeout is now fixed at 99s). (§10)
- Undocumented `nonstandard` parameter on `options/expirations` (retained on the
  options chain, where it is documented). (§3)
- Undocumented `countback` parameter on `options/quotes`. (§3)
- Removed the deprecated `stocks/bulkquotes` methods
  (`GetBulkQuotesAsync`/`GetBulkQuotesCsvAsync`) and `StockBulkQuotesRequest`; use
  `GetQuotesAsync` with multiple symbols (the `stocks/quotes` endpoint now serves
  bulk retrieval). (§3)
- Removed the deprecated `options/strikes` surface
  (`GetStrikesAsync`/`GetStrikesCsvAsync`, `OptionsStrikesRequest`, `OptionStrikes`,
  `OptionsStrikesResponse`); the `/v1/options/strikes/` endpoint is deprecated and
  no longer documented. Use the options chain to discover available strikes.

### Fixed

- Constructors no longer perform synchronous-over-async network I/O; startup
  token validation moved to `CreateAsync`. (§§5, 8.1)
- The news JSON endpoint now honors the `columns` projection. (§3)
- Local `dotnet build` no longer emits the Source Link
  "Source control information is not available - the generated source link is
  empty" warning: Source Link and `ContinuousIntegrationBuild` are gated to CI,
  where the repository resolves normally.

[Unreleased]: https://github.com/MarketDataApp/sdk-csharp/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/MarketDataApp/sdk-csharp/releases/tag/v1.2.0
[1.1.0]: https://github.com/MarketDataApp/sdk-csharp/releases/tag/v1.1.0
[1.0.0]: https://github.com/MarketDataApp/sdk-csharp/releases/tag/v1.0.0
