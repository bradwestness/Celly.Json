# Roadmap

This roadmap tracks planned and exploratory work for the **Celly.Json** package suite (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

Items are sequenced in **Now / Next / Later** order by dependency and practical value. For everything already shipped (through `v1.8.0`), see [CHANGELOG.md](CHANGELOG.md). All work follows the project's core principles: **zero unnecessary third-party dependencies**, **minimal allocations**, **NativeAOT/trimming cleanliness**, and **90%+ test coverage**.

---

## Now (`v1.9.0`)

Query diagnostics, streaming HTTP responses, and compile-time IDE tooling built on top of `v1.8.0` and `CelJsonStreaming`.

### Diagnostics & Streaming HTTP
- **Query index-friendliness & selectivity diagnostics (`Celly.Json.Query`)**
  - Lightweight analyzer that inspects a CEL AST + dialect (e.g., `PostgresJsonbGin`, `MySql`, `CosmosDb`, `SqlServer`, `MongoDB`) and flags predicates that cannot use an index (leading-wildcard `contains`, `size()`, negated containment, or untyped numeric casts missing `JsonSchemaEnv` integer hints).
- **Streaming NDJSON & JSON-array Minimal API `IResult` (`Celly.Json.AspNetCore`)**
  - Zero-DOM `Results.Extensions.CelNdjsonStream(...)` and `Results.Extensions.CelProjectedJsonStream(...)` endpoints composing `CelFilter` + `CelFields` + `CelJsonStreaming.WriteNdjsonAsync` / `WriteJsonArrayAsync` directly against `HttpResponse.BodyWriter` (`application/x-ndjson` or chunked `application/json`) with backpressure and role-based PII redaction.

### Compile-Time Tooling
- **Compile-time CEL Roslyn analyzer (`Celly.Json.Analyzers`)**
  - Zero-runtime-dependency (`DevelopmentDependency=true`) Roslyn analyzer validating constant CEL string literals against a `JsonTypeInfo<T>` or JSON Schema right inside the IDE with compile-time diagnostics.

---

## Next (End-to-End API & Query Composition)

High-leverage capabilities unlocked by `v1.7.0`'s partial evaluation, keyset pagination, and `CelFields` response shaping.

- **Keyset cursor token codec & `CelCursor` Minimal API binder (`Celly.Json.AspNetCore` + `Celly.Json.Query`)**
  - Opaque base64url cursor encoder/decoder (with optional HMAC signing to prevent client tampering) and a `?after=` / `?before=` Minimal API binder with built-in OpenAPI metadata that plugs directly into `CelOrderBy` + `CelSqlQueryTranslator.TranslateKeyset(...)`.
- **Composite `TranslatePage(...)` query builder (`Celly.Json.Query`)**
  - Single-call composition combining `TranslateSelect` (`CelFields`) + `TranslatePartial` (ABAC + `CelFilter`) + `TranslateKeyset` (`CelOrderBy` + cursor) with unified parameter numbering across PostgreSQL, MySQL, SQL Server, SQLite, and Cosmos DB.
- **ABAC-to-SQL Minimal API integration (`Celly.Json.AspNetCore`)**
  - Endpoint helper that binds `ClaimsPrincipal` context + `CelFilter` directly into `CelPartialEvaluator.Fold` / `TranslatePartial` so row-level tenant and role policies push down into parameterized database queries automatically.

---

## Later

Optional ecosystem extensions.

### Ecosystem
- **Dedicated EF Core extensions package (`Celly.Json.EntityFrameworkCore`)** *(if demand warrants)*
  - Only if EF Core-specific APIs requiring a direct `Microsoft.EntityFrameworkCore` reference are needed (e.g., `EF.Functions.JsonContains`, `EF.Functions.Like`, or global query filter integration), keeping `Celly.Json.Query` strictly zero-dependency.

---

> Have a use case or suggestion? Open an issue on [GitHub](https://github.com/bradwestness/Celly.Json/issues).
