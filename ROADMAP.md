# Roadmap

This roadmap tracks planned and exploratory work for the **Celly.Json** package suite (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

All items follow the project's core principles: **zero unnecessary third-party dependencies**, **minimal allocations**, **NativeAOT/trimming cleanliness**, and **90%+ test coverage**.

---

## Now

High-leverage improvements that build directly on the `v1.1.0` foundation.

- **AOT-safe `JsonTypeInfo<T>` overloads (`Celly.Json`)**
  - Add `JsonSchemaEnv.Create(JsonTypeInfo<T>)` (and related overloads) so static CEL type-checking against C# DTOs works with `[JsonSerializable]` source-generated contexts and zero reflection/trim warnings.
- **Rich scalar coercion in LINQ translation (`Celly.Json.Query`)**
  - Support ISO-8601 `DateTime` / `DateTimeOffset`, `Guid`, and `Enum` (string name or numeric value) comparisons in `CelLinqExpressionTranslator` (e.g., `order.status == 'Shipped'`, `order.createdAt >= '2026-01-01T00:00:00Z'`).
- **PostgreSQL `= ANY(@p0)` array parameterization (`Celly.Json.Query`)**
  - Translate `in [...]` list literals in `PostgresJsonbDialect` to `= ANY(@p0)` for better SQL query-plan caching and fewer parameters.

---

## Next

Broader API ergonomics, observability, and query capabilities.

- **Ordering & projection (`Celly.Json.Query`)**
  - Add `OrderByCel(...)` / `ThenByCel(...)` for `IQueryable<T>` (and SQL `ORDER BY` translation) to pair with `WhereCel(...)` for full API filtering/sorting (Google AIP-160 style).
- **Opt-in query / expression caching (`Celly.Json.Query`)**
  - Bounded cache helper for translated `Expression<Func<T, bool>>` and `CelSqlQuery` templates in high-throughput, multi-tenant APIs.
- **Built-in observability (`Celly.Json.AspNetCore`)**
  - Zero-dependency `System.Diagnostics.Metrics.Meter` and `ActivitySource` instrumentation for CEL evaluation latency, `ICelProgramCache` hit/miss rates, and cost-budget rejections (works natively with OpenTelemetry).
- **Request-body CEL policies (`Celly.Json.AspNetCore`)**
  - Allow `.RequireCel(...)` and `AddCelPolicy(...)` to inspect parsed JSON request bodies with configurable bounded buffering, alongside claims, headers, route, and query values.
- **JSON projection / transformation (`Celly.Json`)**
  - Evaluate CEL expressions directly into `Utf8JsonWriter` to reshape, filter, or redact JSON payloads without intermediate object graphs.

---

## Later

Exploratory and longer-term ideas.

- **Compile-time CEL Roslyn analyzer (`Celly.Json.Analyzers`)**
  - Validate constant CEL string literals against a `JsonTypeInfo<T>` or JSON Schema right inside the IDE with compile-time diagnostics.
- **Case-insensitive search & regex helpers (`Celly.Json.Query`)**
  - Dialect-aware case-insensitive string matching (`ILIKE` / `COLLATE` / `LOWER`) and `matches(...)` translation where supported by target databases.
- **Dedicated EF Core extensions package (`Celly.Json.EntityFrameworkCore`)** *(if demand warrants)*
  - Only if EF Core-specific APIs requiring a direct `Microsoft.EntityFrameworkCore` reference are needed (e.g., `EF.Functions.JsonContains`, `EF.Functions.Like`, or global query filter integration), keeping `Celly.Json.Query` strictly zero-dependency.

---

> Have a use case or suggestion? Open an issue on [GitHub](https://github.com/bradwestness/Celly.Json/issues).
