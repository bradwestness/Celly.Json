# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.8.0] - 2026-12-14

### Added
- **Faultline deterministic simulation testing (`Celly.Json.SimulationTests`):** Added a dedicated [Faultline](https://faultline.westness.cc/) DST test suite instrumenting `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query` post-build across `.NET 10` and `.NET 11` (`runtime-async=on`) with zero production footprint—covering `ConcurrentLruCache` bounded-preemption/Hybrid schedule exploration (`SimRunner.ExploreSchedules` + preemption injection), per-await `SweepCancellation` and `SweepException` across `CelJsonStreaming` and `HttpContextActivation`, multi-seed chaotic `SimNetwork` chunked NDJSON streaming, and `Faultline.AspNetCore` Kestrel transport duplex NDJSON streaming with mid-stream client crash (`TCP RST`) recovery.
- **Async streaming filter & projection (`Celly.Json`):** Added `CelJsonStreaming`, `CelJsonStreamOptions`, and `CelProgram` extension methods (`FilterJsonAsync`, `FilterJsonLinesAsync`, `FilterAndProjectJsonAsync`, `FilterAndProjectJsonLinesAsync`) for asynchronous filtering and zero-DOM projection over `IAsyncEnumerable<JsonElement>`, `PipeReader`, `PipeWriter`, and `Stream` pipelines (HTTP chunked NDJSON, Kafka, Event Hubs). Reuses a single `JsonElementActivation` (shared between filter predicate and `CelJsonProjectionOptions.ComputedFields`), pre-compiled projection path trees, and a single `Utf8JsonWriter`, with zero-string UTF-8 NDJSON framing, split-segment BOM handling, `MaxLineBytes` DoS protection, and direct `WriteNdjsonAsync` / `WriteJsonArrayAsync` streaming output.
- **Project site & static API docs (`celly-json.westness.cc`):** Added the GitHub Pages landing site (`site/`), 1200×630 OpenGraph social card, SEO metadata (`robots.txt`, `sitemap.xml`, JSON-LD), and `.github/workflows/publish-docs.yml` generating searchable static API documentation for all three packages via `Ferrous.Tool` (`dotnet fe doc`).

### Changed
- **Reusable projection plans (`Celly.Json`):** `CelJsonProjector.WriteArrayProjection` now reuses a single `JsonElementActivation` across all array elements when evaluating `ComputedFields`.

### Fixed
- **Cancellation token attribution in `CelJsonStreaming` (`Celly.Json`):** Normalized `PipeReader.ReadAsync` and `PipeWriter.FlushAsync` cancellation handling so cancelling `Stream`-backed streaming pipelines preserves the caller's exact `CancellationToken` instead of surfacing `System.IO.Pipelines`' internal linked token (caught by Faultline `SweepCancellation`).

## [1.7.2] - 2026-12-02

### Changed
- **Static analysis (`Ferrous.Analyzers`):** Enabled `Ferrous.Analyzers` (`3.4.0`, `PrivateAssets="all"`) solution-wide with zero runtime dependencies and resolved all reported diagnostics across `Celly.Json`, `Celly.Json.AspNetCore`, `Celly.Json.Query`, tests, and benchmarks.

### Fixed
- **Null-safety, numeric conversion, and concurrency hardening:**
  - Replaced mutable static `JsonSchemaEnv` export options with a thread-safe `Lazy<JsonSerializerOptions>` marked read-only (`FE0501`).
  - Replaced `ValueTuple` dictionary key in `CelLinqMetadataCache` with a `readonly record struct` to avoid boxing on lookups (`FE0437`).
  - Added checked narrowing casts for `ulong`→`long` (`JsonNodeConverter`, `CelSqlQueryTranslator`) and `long`→`int` (`HttpContextActivation`) (`FE0415`).
  - Replaced direct `double ==` comparisons in `JsonElementConverter` with NaN-safe `.Equals(...)` checks (`FE0416`).
  - Eliminated null-forgiving (`!`) operators across all libraries via pattern matching, `[NotNullWhen(true)]`, and `NullValue.Instance` defaults (`FE0406`).

## [1.7.1] - 2026-12-02

### Fixed
- **Untyped numeric cast safety in SQL translation (`Celly.Json.Query`):** Widened integer-literal type inference in `CelSqlQueryTranslator` and untyped integer cursor inference in `CelKeysetPaginator` to `CelQueryValueKind.Number` (`::double precision` on PostgreSQL, `FLOAT` on SQL Server, `DOUBLE` on MySQL) so untyped JSON fields holding decimal values (e.g., `95.5`) no longer raise cast errors or truncate when compared against integer literals (e.g., `score > 85`, `score in [40, 82, 95]`). Fields statically declared as `"type": "integer"` via `JsonSchemaEnv` continue to emit exact `::bigint` / `BIGINT` / `SIGNED` casts.
- **`README.md` Quick Start:** Fixed stale `TranslatedSqlQuery` / `.Sql` references to use `CelSqlQuery` / `.WhereClause`.

## [1.7.0] - 2026-12-01

### Added
- **Partial evaluation & residual AST folding (`Celly.Json` + `Celly.Json.Query`):** Added `CelPartialEvaluator` (`Fold`, `CombineAnd`, `CombineOr`) in `Celly.Json` and `CelSqlQueryTranslator.TranslatePartial(...)` in `Celly.Json.Query` to fold known runtime context (e.g., `user.tenantId`, `user.roles`) into simplified residual CEL ASTs with boolean short-circuiting, comprehension folding, and checked `TypeMap` preservation for ABAC-to-SQL pushdown.
- **Keyset / cursor pagination from `ORDER BY` (`Celly.Json.Query`):** Added `CelSqlQueryTranslator.TranslateKeyset(...)`, `CelKeysetDirection` (`After`, `Before`), `CelSqlQuery.CombineAnd(...)`, and `ICelQueryDialect.SupportsRowValueComparison` to emit deterministic row-value tuple predicates (`(a, b) < (@p0, @p1)` on PostgreSQL, MySQL, and SQLite) or lexicographic disjunctions (for mixed directions, SQL Server, and Cosmos DB) with parameter-offset composition.
- **Declarative response shaping with `CelFields` (`Celly.Json.AspNetCore` + `Celly.Json`):** Added `CelFields` Minimal API query-string binder (`?fields=...` with OpenAPI metadata, `Intersect`, `Except`, `ToProjectionOptions`, `ToProjectionOptionsForUser`), `CelJsonProjectedHttpResult`, `Results.Extensions.CelProjectedJson(...)`, and `CelJsonProjector.WriteArrayProjection(...)` for zero-DOM streaming projection and role-based PII redaction.
- **MySQL / MariaDB JSON dialect (`Celly.Json.Query`):** Added `MySqlJsonDialect` and `CelQueryDialects.MySql` supporting `->>`, `JSON_EXTRACT`, `JSON_CONTAINS`, `JSON_CONTAINS_PATH`, `JSON_LENGTH`, `JSON_TABLE` comprehensions, `REGEXP_LIKE`, backtick-quoted `SELECT` aliases, and row-value keyset pagination.

## [1.6.0] - 2026-11-30

### Added
- **Zero-DOM JSON projection, PII redaction & RFC 7396 Merge Patch (`Celly.Json`):** Added `CelJsonProjector` (`WriteProjection`, `ProjectToString`, `ProjectToUtf8Bytes`, `WriteMergePatch`, `CreateMergePatchString`) and `CelJsonProjectionOptions` to reshape, filter, redact, augment with CEL-computed fields, or emit RFC 7396 Merge Patches directly via `Utf8JsonWriter`.
- **Dynamic `SELECT` / AIP-157 field-mask projection (`Celly.Json.Query`):** Added `CelSqlQueryTranslator.TranslateSelect(...)`, `CelQueryCache.GetOrTranslateSelect(...)`, and `ICelQueryDialect.FormatSelectAlias(...)` with full `CelQueryPolicy`, `CelFieldMapping`, and schema type-cast support across PostgreSQL, Cosmos DB, SQL Server, and SQLite.
- **Case-insensitive search & regex helpers (`Celly.Json.Query`):** Added dialect-aware `containsIgnoreCase`, `startsWithIgnoreCase`, `endsWithIgnoreCase`, `lowerAscii()` / `toLower()`, and `matches(...)` regex translation across SQL dialects (`ILIKE ... ESCAPE '\'` + `~` on PostgreSQL, native `ignoreCase: true` + `RegexMatch` on Cosmos DB, `LOWER(...)` on SQL Server & SQLite), MongoDB (`$regex` / `$options: "i"`), and EF Core / LINQ (`ToLower()`, `Regex.IsMatch`).
- **Cost-budget endpoint filter (`Celly.Json.AspNetCore`):** Added `CelCostLimitFilter` and `.WithCelCostLimit(...)` on `RouteHandlerBuilder` / `RouteGroupBuilder` using `CelEnv.EstimateCost` + `ICostEstimator` to reject over-budget or unbounded CEL queries with RFC 9457 `422` `ProblemDetails` and `celly.aspnetcore.limit_rejections` (`celly.limit_type = "cost_budget"`) telemetry.
- **Built-in OpenAPI metadata (`Celly.Json.AspNetCore`):** Implemented `IEndpointParameterMetadataProvider` on `CelFilter` and `CelOrderBy`, publishing `CelQueryParameterMetadata` to endpoint metadata automatically for .NET 10 OpenAPI document generators.

## [1.5.1] - 2026-11-30

### Fixed
- `README.md`: replaced raw HTML logo markup (`<p>`/`<img>`) with pure Markdown referencing `assets/icon.png` so the package README renders the logo properly on NuGet.org.

## [1.5.0] - 2026-11-30

### Added
- PostgreSQL `jsonb` GIN `@>` containment optimization (`CelQueryDialects.PostgresJsonbGin` / `new PostgresJsonbDialect(useGinContainment: true)`) in `Celly.Json.Query`, emitting parameterized `(doc @> CAST(@p0 AS jsonb))` predicates for constant equality and constant-in-array checks.
- Minimal API query binders (`CelFilter`, `CelOrderBy`, `CelOrderByClauseInfo`) and RFC 9457 `ProblemDetails` endpoint filter (`CelProblemDetailsFilter` / `.WithCelProblemDetails()`) in `Celly.Json.AspNetCore`.
- OpenAPI 3.0 `"nullable": true`, non-backtracking regex `"patternProperties"`, and `"dependentRequired"` support in `JsonSchemaTypeProvider` (`Celly.Json`).

### Fixed
- Reconciled positive entry-count drift in `ConcurrentLruCache` when a concurrent `Clear()` races with an in-flight `Store()`.

## [1.4.0] - 2026-11-30

### Added
- `CelQueryCache` bounded, lock-free-read LRU query cache with non-blocking background eviction in `Celly.Json.Query` — enabled by default via `CelQueryCache.Default` (1,024 entries) across `CelSqlQueryTranslator`, `MongoFilterTranslator`, and `CelLinqExpressionTranslator`, with `CelQueryCache.Disabled` opt-out and custom per-instance caching.
- `CellyAspNetCoreTelemetry` zero-dependency `Meter` (`Celly.Json.AspNetCore`) and `ActivitySource` (`Celly.Json.AspNetCore`) observability in `Celly.Json.AspNetCore` covering CEL evaluation counts/durations, `CelProgramCache` hit/miss counters, `EvalLimits` cost-budget rejections, and `celly.eval` tracing spans.

### Changed
- Upgraded `CelProgramCache` in `Celly.Json.AspNetCore` from fill-and-cap to lock-free-read LRU with non-blocking background eviction when `maxEntries` is reached.
- Made `CelFieldMapping` and `CelLinqMapping<T>` in `Celly.Json.Query` immutable (copy-on-write `FrozenDictionary`) so cached translations can never become stale from post-use mutation.

## [1.3.0] - 2026-11-30

### Added
- `CelQueryPolicy` AST safety guardrails in `Celly.Json.Query` (`MaxAstDepth`, `MaxInListSize`, `MaxComprehensionDepth`, `AllowedFields`, `DeniedFields`) enforced before LINQ, SQL, and MongoDB translation.
- `CelLinqMapping<T>` strongly-typed expression mapper for `CelLinqExpressionTranslator` (supports renaming, nested property flattening, computed expressions, and strict allowlist mode via `AllowUnmappedProperties(false)`).
- `[CelPropertyName("...")]` and `[CelIgnore]` attributes in `Celly.Json.Query` for controlling CEL property names and hiding sensitive CLR properties from `CelLinqExpressionTranslator` without affecting JSON serialization.
- `CelFieldMapping` NativeAOT-safe path-to-path field mapper (exact and prefix remapping, plus strict `allowUnmapped: false` mode) for `CelSqlQueryTranslator` and `MongoFilterTranslator`.

## [1.2.0] - 2026-11-29

### Added
- NativeAOT-safe `JsonSchemaTypeProvider.FromTypeInfo<T>(JsonTypeInfo<T>, ...)` overload in `Celly.Json`.
- Rich scalar coercion in `CelLinqExpressionTranslator` (`Celly.Json.Query`) supporting `Enum` (case-insensitive string names, numeric values, and relational ordering), `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, and `timestamp(...)` literals (including nullable variants and `in [...]` lists).
- `ICelQueryDialect.FormatInArrayParameter(...)` and PostgreSQL `= ANY(@p0)` single-parameter typed array translation in `PostgresJsonbDialect` for homogeneous constant `in [...]` list literals.
- AIP-160 style ordering in `Celly.Json.Query`: `OrderByCel(...)`, `OrderByDescendingCel(...)`, `ThenByCel(...)`, `ThenByDescendingCel(...)`, and `TranslateKeySelector<T>(...)` for `IQueryable<T>`, plus `CelSqlQueryTranslator.TranslateOrderBy(...)` and `CelSqlQuery.ToSelectSql(..., orderByClause)` for SQL dialects.

## [1.1.1] - 2026-11-29

### Added
- Dedicated package-specific NuGet READMEs for `Celly.Json.AspNetCore` and `Celly.Json.Query`.
- Keep a Changelog `CHANGELOG.md` (wired into GitHub Releases), `ROADMAP.md`, `CONTRIBUTING.md`, `SECURITY.md`, and pull request template.

### Changed
- Enforced stricter `.NET` Roslyn formatting and blank-line conventions (`IDE0055`, `IDE2000`–`IDE2006`) in `.editorconfig`.

## [1.1.0] - 2026-11-29

### Added
- `CelLinqExpressionTranslator` and `IQueryable<T>.WhereCel(...)` in `Celly.Json.Query` for translating CEL expressions into strongly-typed `Expression<Func<T, bool>>` trees compatible with Entity Framework Core (including `OwnsOne(...).ToJson()` owned JSON columns), Cosmos/Mongo LINQ providers, and LINQ-to-Objects — with zero ORM dependencies.
- `Translate_LinqExpression` benchmark in `Celly.Json.Benchmarks`.

### Changed
- Cached per-type reflection metadata (`FrozenDictionary` property maps, `Count` property, `IEnumerable<T>` element type) and closed generic `Enumerable` / `List<T>` reflection handles for the lifetime of the process in `CelLinqExpressionTranslator`.
- Upgraded GitHub Actions workflow actions (`checkout@v7`, `setup-dotnet@v6`, `upload-artifact@v7`, `download-artifact@v8`) to Node 24-native major versions.

## [1.0.1] - 2026-11-29

### Added
- BenchmarkDotNet baselines for `Celly.Json.AspNetCore` and `Celly.Json.Query` alongside `Celly.Json`.
- Enforced a 90% per-package line coverage floor across `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query` in CI.

### Changed
- Pooled serialization and request-body buffers and made ASP.NET Core role claim collections lazy to reduce allocations.
- Updated `AGENTS.md` to document `Celly.Json.Query`, the 90% coverage floor, and containerized integration tests.

### Fixed
- Used the generic `JsonSerializerOptions.GetTypeInfo<T>()` overload on `net11.0` to satisfy `CA2263`.

## [1.0.0] - 2026-11-29

### Added
- `Celly.Json.Query` package for zero-driver-dependency CEL-to-database query translation:
  - `CelSqlQueryTranslator` with `CosmosSqlDialect`, `PostgresJsonbDialect`, `SqlServerJsonDialect`, and `SqliteJsonDialect`.
  - `MongoFilterTranslator` emitting MongoDB Extended JSON filter documents.
- Containerized Testcontainers integration test suite (`Celly.Json.Query.IntegrationTests`) running in parallel in CI against PostgreSQL, SQL Server, MongoDB, and Azure Cosmos DB Emulator.

## [0.2.0] - 2026-11-29

### Added
- `Celly.Json.AspNetCore` package with lazy `HttpContextActivation`, `AddCelPolicy(...)` authorization policies, Minimal API `.RequireCel(...)` endpoint filters, `ICelProgramCache`, `AddCellyJson(...)`, and zero-copy `Results.Extensions.CelJson(CelValue)`.
- Multi-targeting for `net10.0` and `net11.0` (with `runtime-async=on` on `net11.0`).
- Root `AGENTS.md` documenting repository invariants, build/test commands, and documentation workflows.

## [0.1.0] - 2026-11-28

### Added
- Initial release of `Celly.Json`:
  - Lazy, minimal-allocation `System.Text.Json` CEL activation (`JsonElement`, `JsonDocument`, `JsonNode`) with `Utf8JsonWriter` serialization (`CelJsonWriter`).
  - JSON Schema static type-checking (`JsonSchemaEnv`, `JsonSchemaEnv.Create<T>()`) and schema-driven cost estimation (`JsonSchemaCostEstimator`).
  - `JsonLibrary` (`json.parse` / `json.stringify`), typed evaluation helpers, and NDJSON streaming helpers.

[Unreleased]: https://github.com/bradwestness/Celly.Json/compare/v1.8.0...HEAD
[1.8.0]: https://github.com/bradwestness/Celly.Json/compare/v1.7.2...v1.8.0
[1.7.2]: https://github.com/bradwestness/Celly.Json/compare/v1.7.1...v1.7.2
[1.7.1]: https://github.com/bradwestness/Celly.Json/compare/v1.7.0...v1.7.1
[1.7.0]: https://github.com/bradwestness/Celly.Json/compare/v1.6.0...v1.7.0
[1.6.0]: https://github.com/bradwestness/Celly.Json/compare/v1.5.1...v1.6.0
[1.5.1]: https://github.com/bradwestness/Celly.Json/compare/v1.5.0...v1.5.1
[1.5.0]: https://github.com/bradwestness/Celly.Json/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/bradwestness/Celly.Json/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/bradwestness/Celly.Json/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/bradwestness/Celly.Json/compare/v1.1.1...v1.2.0
[1.1.1]: https://github.com/bradwestness/Celly.Json/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/bradwestness/Celly.Json/compare/v1.0.1...v1.1.0
[1.0.1]: https://github.com/bradwestness/Celly.Json/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/bradwestness/Celly.Json/compare/v0.2.0...v1.0.0
[0.2.0]: https://github.com/bradwestness/Celly.Json/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/bradwestness/Celly.Json/releases/tag/v0.1.0
