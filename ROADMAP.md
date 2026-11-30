# Roadmap

This roadmap tracks planned and exploratory work for the **Celly.Json** package suite (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

Items are sequenced by dependency order and practical value. All work follows the project's core principles: **zero unnecessary third-party dependencies**, **minimal allocations**, **NativeAOT/trimming cleanliness**, and **90%+ test coverage**.

---

## Now

Foundational projection, search, and API hardening primitives that unlock downstream features.

### Projection & Transformation
- **JSON projection, transformation & redaction (`Celly.Json`)**
  - Evaluate CEL expressions directly into `Utf8JsonWriter` to reshape, filter, redact sensitive fields (PII), or emit RFC 7396 Merge Patches without intermediate object graphs.
- **Dynamic `SELECT` / field-mask projection (`Celly.Json.Query`)**
  - Pair `WhereCel` + `OrderByCel` with `CelSqlQueryTranslator.TranslateSelect(...)` (Google AIP-157 field-mask style) to project only requested JSON paths from the database.

### Query Search
- **Case-insensitive search & regex helpers (`Celly.Json.Query`)**
  - Dialect-aware case-insensitive string matching (`ILIKE` / `COLLATE` / `LOWER`) and `matches(...)` translation where supported by target databases.

### ASP.NET Core API Hardening & OpenAPI
- **Cost-budget endpoint filter (`Celly.Json.AspNetCore`)**
  - Add `WithCelCostLimit(...)` using `JsonSchemaTypeProvider.CostEstimator` + `env.EstimateCost(...)` to reject overly expensive user-supplied `?filter=` expressions before evaluation or database translation, returning RFC 9457 `400`/`422` `ProblemDetails`.
- **Built-in OpenAPI metadata for `CelFilter` & `CelOrderBy` (`Celly.Json.AspNetCore`)**
  - Implement `IEndpointParameterMetadataProvider` so .NET 10's built-in OpenAPI document generation automatically emits clean query parameter schemas, descriptions, and examples.

---

## Next

High-leverage production patterns built on top of the **Now** primitives.

### Policy Pushdown & Security
- **Partial evaluation / residual AST folding (`Celly.Json` + `Celly.Json.Query`)**
  - Fold known runtime context (e.g., `user.tenantId`, `user.roles`) into a simplified residual CEL AST so authorization policies and user `?filter=` expressions compose into a single parameterized SQL `WHERE` clause (row-level security / ABAC-to-SQL pushdown).

### Pagination & Response Shaping
- **Keyset / cursor pagination from `CelOrderBy` (`Celly.Json.Query`)**
  - Generate deterministic keyset `WHERE` predicates (e.g., `(created_at, id) < (@c0, @c1)`) from AIP-160 ordering clauses to replace slow `OFFSET` scans on large tables.
- **Declarative response shaping with `CelFields` (`Celly.Json.AspNetCore`)**
  - Bind `?fields=...` (AIP-157 field masks) and pair with `Celly.Json` projection to trim or redact JSON responses per request or user role.

### Dialect Expansion
- **MySQL / MariaDB JSON dialect (`Celly.Json.Query`)**
  - Add `MySqlJsonDialect` (`->>`, `JSON_CONTAINS`, `JSON_LENGTH`) to complete the major relational database matrix alongside PostgreSQL, SQL Server, SQLite, Cosmos DB, and MongoDB.

---

## Later

Streaming pipelines, diagnostics, IDE tooling, and optional ecosystem extensions.

### Streaming & Diagnostics
- **Async streaming filter & projection (`Celly.Json`)**
  - `IAsyncEnumerable<JsonElement>` and `PipeReader` streaming helpers for HTTP chunked NDJSON, Kafka, or Event Hubs pipelines using a single reused activation.
- **Query index-friendliness diagnostics (`Celly.Json.Query`)**
  - Lightweight analyzer that inspects a CEL AST + dialect (e.g., `PostgresJsonbGin`) and flags predicates that cannot use an index (leading-wildcard `contains`, `size()`, negated containment).

### Tooling & Ecosystem
- **Compile-time CEL Roslyn analyzer (`Celly.Json.Analyzers`)**
  - Validate constant CEL string literals against a `JsonTypeInfo<T>` or JSON Schema right inside the IDE with compile-time diagnostics.
- **Dedicated EF Core extensions package (`Celly.Json.EntityFrameworkCore`)** *(if demand warrants)*
  - Only if EF Core-specific APIs requiring a direct `Microsoft.EntityFrameworkCore` reference are needed (e.g., `EF.Functions.JsonContains`, `EF.Functions.Like`, or global query filter integration), keeping `Celly.Json.Query` strictly zero-dependency.

---

> Have a use case or suggestion? Open an issue on [GitHub](https://github.com/bradwestness/Celly.Json/issues).
