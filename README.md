[![Celly.Json Logo](https://raw.githubusercontent.com/bradwestness/Celly.Json/main/assets/icon.png)](https://celly-json.westness.cc/)

# Celly.Json

[![CI](https://github.com/bradwestness/Celly.Json/actions/workflows/ci.yml/badge.svg)](https://github.com/bradwestness/Celly.Json/actions/workflows/ci.yml)
[![Website & API Docs](https://github.com/bradwestness/Celly.Json/actions/workflows/publish-docs.yml/badge.svg)](https://celly-json.westness.cc/)
[![NuGet](https://img.shields.io/nuget/v/Celly.Json.svg)](https://www.nuget.org/packages/Celly.Json/)
[![.NET 10 / .NET 11](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE)

[Website](https://celly-json.westness.cc) · [API Docs](https://celly-json.westness.cc/api/) · [Wiki](https://github.com/bradwestness/Celly.Json/wiki) · [Roadmap](https://github.com/bradwestness/Celly.Json/blob/main/ROADMAP.md) · [Changelog](https://github.com/bradwestness/Celly.Json/blob/main/CHANGELOG.md)

High-performance, minimal-allocation `System.Text.Json` evaluation, JSON Schema / OpenAPI 3.0 static type checking, ASP.NET Core integration, and database query translation for [Celly](https://github.com/bsidio/celly) (Google Common Expression Language for .NET).

## Packages

| Package | NuGet | Dependencies | Purpose |
| :--- | :--- | :--- | :--- |
| **`Celly.Json`** | [![NuGet](https://img.shields.io/nuget/v/Celly.Json.svg)](https://www.nuget.org/packages/Celly.Json/) | `Celly` + BCL | Zero-eager-materialization `System.Text.Json` evaluation, JSON Schema / OpenAPI 3.0 static type checking, `JsonLibrary`, and direct CEL → JSON serialization |
| **`Celly.Json.AspNetCore`** | [![NuGet](https://img.shields.io/nuget/v/Celly.Json.AspNetCore.svg)](https://www.nuget.org/packages/Celly.Json.AspNetCore/) | `Celly.Json` + `Microsoft.AspNetCore.App` | `HttpContext` activation, policy authorization, Minimal API `CelFilter`/`CelOrderBy` binders, RFC 9457 `ProblemDetails`, `CelProgramCache`, and OpenTelemetry metrics/tracing |
| **`Celly.Json.Query`** | [![NuGet](https://img.shields.io/nuget/v/Celly.Json.Query.svg)](https://www.nuget.org/packages/Celly.Json.Query/) | `Celly.Json` only (zero DB drivers) | Parameterized CEL → SQL / JSON / MongoDB / `IQueryable<T>` (EF Core) translation, PostgreSQL `jsonb` GIN `@>` containment, AIP-160 ordering, `CelQueryPolicy`, and LRU caching |

```bash
dotnet add package Celly.Json
dotnet add package Celly.Json.AspNetCore
dotnet add package Celly.Json.Query
```

Multi-targets **.NET 10.0** (`net10.0`) and **.NET 11.0** (`net11.0`, with Runtime Async enabled). Full **NativeAOT** and **IL trimming** support across all packages.

---

## Features

### `Celly.Json` — Core Evaluation, Schema Checking & Serialization
- **Zero eager materialization:** Evaluates CEL directly over `JsonElement`, `JsonDocument`, `JsonObject`, and `JsonArray` without converting payloads to `Dictionary<string, object?>` / `List<object?>`.
- **Reusable activations & async streaming:** `JsonElementActivation.Reset(...)`, `JsonNodeActivation.Reset(...)`, `FilterJsonArray`, `FilterJsonLines`, and async `IAsyncEnumerable<JsonElement>` / `PipeReader` / `PipeWriter` filtering & projection (`CelJsonStreaming`, `FilterJsonAsync`, `FilterJsonLinesAsync`) with inline lookup caching.
- **Full `ListValue` integration:** Zero-allocation `in` / `==` scans, list concatenation, optional indexing (`arr[?0]`), and comprehensions (`all`, `exists`, `map`, `filter`).
- **JSON Schema & OpenAPI 3.0 static type checking:** `JsonSchemaEnv.Create(...)` / `JsonSchemaTypeProvider` support Draft-07, Draft 2020-12, and OpenAPI 3.0 (`nullable: true`, `patternProperties` with ReDoS-safe `RegexOptions.NonBacktracking`, `dependentRequired`, `$ref`/`$defs`, `allOf`/`anyOf`/`oneOf`, `enum`, `additionalProperties`, `format` mapping, and AOT-safe `FromTypeInfo<T>`).
- **Static cost estimation & `JsonLibrary`:** Translates schema `maxLength`/`maxItems`/`maxProperties` into Celly `ICostEstimator` hints, and adds `json.parse(string)` / `json.stringify(dyn)` inside CEL.
- **Direct CEL → JSON serialization:** `CelJsonWriter.Write(...)`, `ToJsonString()`, `ToUtf8JsonBytes()`, and `ToJsonNode()`.

### `Celly.Json.AspNetCore` — ASP.NET Core & Minimal APIs
- **Minimal API query binders & `ProblemDetails`:** Bind `?filter=...` (`CelFilter`) and `?orderBy=...` / `?order_by=...` (`CelOrderBy`) directly in Minimal API handlers with automatic `CelEnv` schema type-checking, and attach `.WithCelProblemDetails()` for RFC 9457 `400 Bad Request` responses.
- **Authorization & endpoint filters:** Express authorization policies and endpoint filters in CEL against `request`, `user`, `claims`, `route`, `query`, `headers`, and JSON request bodies via `HttpContextActivation`.
- **Caching & observability:** Thread-safe lock-free-read LRU `CelProgramCache` with non-blocking background eviction and `CellyAspNetCoreTelemetry` (`Meter` + `ActivitySource`).

### `Celly.Json.Query` — Database & LINQ Query Translation
- **Multi-dialect parameterized SQL & NoSQL:** Translates CEL filter ASTs and AIP-160 `orderBy` clauses into parameterized queries for **PostgreSQL `jsonb`** (including opt-in GIN `@>` containment via `CelQueryDialects.PostgresJsonbGin`), **SQL Server JSON**, **SQLite JSON**, **Azure Cosmos DB SQL**, and **MongoDB**.
- **EF Core / `IQueryable<T>` pushdown:** `WhereCel`, `OrderByCel`, and `ThenByCel` with fluent `CelLinqMapping<T>`, `[CelPropertyName]`, and `[CelIgnore]` attributes.
- **Security & performance:** `CelQueryPolicy` (field allowlists/denylists, max AST depth/nodes, disabled operators) and default lock-free-read LRU caching (`CelQueryCache.Default`).

---

## Quick Start

### 1. Evaluate & Type-Check JSON (`Celly.Json`)

```csharp
using System.Text.Json;
using Celly;
using Celly.Json;

CelEnv env = JsonSchemaEnv.Create("""
    {
      "type": "object",
      "properties": {
        "user": {
          "type": "object",
          "properties": {
            "age": { "type": "integer" },
            "roles": { "type": "array", "items": { "type": "string" } }
          }
        }
      }
    }
    """);

CelProgram program = env.Compile("user.age >= 18 && 'admin' in user.roles");

using JsonDocument doc = JsonDocument.Parse("""
    { "user": { "age": 32, "roles": ["viewer", "admin"] } }
    """);

// Lazy evaluation directly over JsonDocument (no Dictionary allocation)
bool allowed = program.EvalJsonBool(doc); // true
```

### 2. Minimal API Filtering, Ordering & `ProblemDetails` (`Celly.Json.AspNetCore`)

```csharp
using Celly.Json.AspNetCore;
using Celly.Json.Query;

var api = app.MapGroup("/orders").WithCelProblemDetails();

api.MapGet("/", (CelFilter filter, CelOrderBy orderBy, CelQueryPolicy policy) =>
{
    var sql = filter.HasValue
        ? CelSqlQueryTranslator.Translate(filter.Ast!, CelQueryDialects.PostgresJsonbGin, policy: policy)
        : null;
    // Execute parameterized query with sql.WhereClause and sql.Parameters
    return Results.Ok(new { sql?.WhereClause, Clauses = orderBy.Clauses.Count });
});
```

### 3. Parameterized Database & LINQ Pushdown (`Celly.Json.Query`)

```csharp
using Celly.Json.Query;

// PostgreSQL jsonb with GIN containment (@>)
CelSqlQuery pg = CelSqlQueryTranslator.Translate(
    "status == 'paid' && 'rush' in tags",
    CelQueryDialects.PostgresJsonbGin,
    rootSource: "data");
// pg.WhereClause => "((data @> CAST(@p0 AS jsonb)) AND (data @> CAST(@p1 AS jsonb)))"

// EF Core / IQueryable<T> filtering & AIP-160 ordering
IQueryable<Order> query = db.Orders
    .WhereCel("status == 'paid' && total >= 100")
    .OrderByCel("createdAt desc, id asc");
```

---

## Benchmarks (`.NET 10.0`, BenchmarkDotNet `MemoryDiagnoser`)

| Benchmark | Mean | Allocated | vs. Naive Eager |
| :--- | ---: | ---: | :--- |
| `Policy_NaiveEagerDictionary` | `19,375.4 ns` | `85,416 B` | Baseline |
| `Policy_CellyJson_EvalJson` | `273.1 ns` | `504 B` | **71× faster**, **169× less alloc** |
| `Policy_CellyJson_ReusableActivation` | `268.6 ns` | `384 B` | **72× faster**, **222× less alloc** |
| `Policy_CellyJson_JsonObject` | `187.2 ns` | `296 B` | **103× faster**, **288× less alloc** |
| `Comprehension100_NaiveEagerDictionary` | `55,508.1 ns` | `214,680 B` | Baseline |
| `Comprehension100_CellyJson_ReusableActivation` | `8,503.5 ns` | `14,992 B` | **6.5× faster**, **14.3× less alloc** |

---

## Documentation

- Project site & generated API docs: **[celly-json.westness.cc](https://celly-json.westness.cc/)** · **[API Reference](https://celly-json.westness.cc/api/)**
- Full user guides and examples: **[Celly.Json Wiki](https://github.com/bradwestness/Celly.Json/wiki)**
  - [JSON Schema & OpenAPI 3.0 Type Checking](https://github.com/bradwestness/Celly.Json/wiki/JSON-Schema-Type-Checking)
  - [ASP.NET Core Integration](https://github.com/bradwestness/Celly.Json/wiki/ASP.NET-Core)
  - [Database & LINQ Query Translation](https://github.com/bradwestness/Celly.Json/wiki/Database-Query-Translation)
  - [Benchmarks & Performance](https://github.com/bradwestness/Celly.Json/wiki/Benchmarks-and-Performance)
- Release history: **[CHANGELOG.md](https://github.com/bradwestness/Celly.Json/blob/main/CHANGELOG.md)**
- Planned work: **[ROADMAP.md](https://github.com/bradwestness/Celly.Json/blob/main/ROADMAP.md)**

## Build, Test & Benchmark

```bash
dotnet test -c Release --filter "Category!=Integration"
dotnet run --project benchmarks/Celly.Json.Benchmarks/Celly.Json.Benchmarks.csproj -c Release -f net10.0 -- --job short --filter "*"
```

## License

Licensed under the [MIT License](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE).
