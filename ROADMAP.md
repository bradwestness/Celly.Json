# Roadmap

This roadmap tracks planned and exploratory work for the **Celly.Json** package suite (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

Items are sequenced by dependency order and practical value. All work follows the project's core principles: **zero unnecessary third-party dependencies**, **minimal allocations**, **NativeAOT/trimming cleanliness**, and **90%+ test coverage**.

---

## Now (`v1.8.0`)

Streaming pipelines, query diagnostics, and compile-time IDE tooling built on top of `v1.7.0`.

### Streaming & Diagnostics
- **Async streaming filter & projection (`Celly.Json`)**
  - `IAsyncEnumerable<JsonElement>` and `PipeReader` streaming helpers for HTTP chunked NDJSON, Kafka, or Event Hubs pipelines using a single reused activation.
- **Query index-friendliness diagnostics (`Celly.Json.Query`)**
  - Lightweight analyzer that inspects a CEL AST + dialect (e.g., `PostgresJsonbGin`) and flags predicates that cannot use an index (leading-wildcard `contains`, `size()`, negated containment).

### Compile-Time Tooling
- **Compile-time CEL Roslyn analyzer (`Celly.Json.Analyzers`)**
  - Validate constant CEL string literals against a `JsonTypeInfo<T>` or JSON Schema right inside the IDE with compile-time diagnostics.

---

## Later

Optional ecosystem extensions.

### Ecosystem
- **Dedicated EF Core extensions package (`Celly.Json.EntityFrameworkCore`)** *(if demand warrants)*
  - Only if EF Core-specific APIs requiring a direct `Microsoft.EntityFrameworkCore` reference are needed (e.g., `EF.Functions.JsonContains`, `EF.Functions.Like`, or global query filter integration), keeping `Celly.Json.Query` strictly zero-dependency.

---

> Have a use case or suggestion? Open an issue on [GitHub](https://github.com/bradwestness/Celly.Json/issues).
