# Roadmap

This roadmap tracks planned and exploratory work for the **Celly.Json** package suite (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

All items follow the project's core principles: **zero unnecessary third-party dependencies**, **minimal allocations**, **NativeAOT/trimming cleanliness**, and **90%+ test coverage**.

---

## Now

Broader API ergonomics, database optimizations, and schema capabilities.

- **PostgreSQL `jsonb` GIN index (`@>`) optimization (`Celly.Json.Query`)**
  - Opt-in mode in `PostgresJsonbDialect` to emit `@>` containment predicates (e.g., `doc @> '{"tier":"pro"}'::jsonb` and array containment via `@>`) so PostgreSQL can use `jsonb_path_ops` GIN indexes instead of sequential `#>>` / `jsonb_array_elements` scans.
- **Minimal API query binders & `ProblemDetails` (`Celly.Json.AspNetCore`)**
  - Bind `?filter=...&orderBy=...` directly in Minimal API handler signatures (`CelFilter<T>`, `CelOrderBy<T>`) via `BindAsync`, returning RFC 9457 `ProblemDetails` (`400 Bad Request`) automatically on invalid CEL syntax or disallowed fields.
- **OpenAPI 3.0 schema compatibility (`Celly.Json`)**
  - Recognize OpenAPI 3.0 `"nullable": true` (and `patternProperties` / `dependentRequired`) alongside JSON Schema Draft 2020-12 in `JsonSchemaTypeProvider`.

---

## Next

- **JSON projection / transformation (`Celly.Json`)**
  - Evaluate CEL expressions directly into `Utf8JsonWriter` to reshape, filter, or redact JSON payloads without intermediate object graphs.
- **Dynamic `SELECT` / field-mask projection (`Celly.Json.Query`)**
  - Pair `WhereCel` + `OrderByCel` with `CelSqlQueryTranslator.TranslateSelect(...)` (Google AIP-157 / field-mask style) to project only requested JSON paths from the database.
- **Case-insensitive search & regex helpers (`Celly.Json.Query`)**
  - Dialect-aware case-insensitive string matching (`ILIKE` / `COLLATE` / `LOWER`) and `matches(...)` translation where supported by target databases.

---

## Later

Exploratory and longer-term ideas.

- **Compile-time CEL Roslyn analyzer (`Celly.Json.Analyzers`)**
  - Validate constant CEL string literals against a `JsonTypeInfo<T>` or JSON Schema right inside the IDE with compile-time diagnostics.
- **Dedicated EF Core extensions package (`Celly.Json.EntityFrameworkCore`)** *(if demand warrants)*
  - Only if EF Core-specific APIs requiring a direct `Microsoft.EntityFrameworkCore` reference are needed (e.g., `EF.Functions.JsonContains`, `EF.Functions.Like`, or global query filter integration), keeping `Celly.Json.Query` strictly zero-dependency.

---

> Have a use case or suggestion? Open an issue on [GitHub](https://github.com/bradwestness/Celly.Json/issues).
