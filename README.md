# Celly.Json

[![CI](https://github.com/bradwestness/Celly.Json/actions/workflows/ci.yml/badge.svg)](https://github.com/bradwestness/Celly.Json/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/Celly.Json.svg)](https://www.nuget.org/packages/Celly.Json/)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE)

High-performance, minimal-allocation `System.Text.Json` adapter, JSON Schema static type checker, and result serializer for [Celly](https://github.com/bsidio/celly) (Google Common Expression Language for .NET).

## Installation

```bash
dotnet add package Celly.Json
```

Requires **.NET 10.0** or later (`net10.0`). Zero external dependencies beyond `Celly` and the BCL (`System.Text.Json`), with full **NativeAOT** and **IL trimming** support.

## Features

- **Zero eager materialization:** Evaluates CEL expressions directly over `JsonElement`, `JsonDocument`, `JsonObject`, and `JsonArray` without converting the JSON payload into intermediate `Dictionary<string, object?>` / `List<object?>` trees.
- **Reusable activations:** `JsonElementActivation.Reset(JsonElement)` and `JsonNodeActivation.Reset(JsonObject)` allow hot loops to reuse activation instances with an inline 4-slot lookup cache.
- **Full `ListValue` integration:** `JsonElementListValue` and `JsonNodeListValue` inherit from Celly's `ListValue` with lazy `IReadOnlyList<CelValue>` backing and zero-allocation `in` / `==` scans—so `[0] + arr`, `arr == [1, 2]`, `arr[?0]`, `size(arr)`, and comprehensions (`all`, `exists`, `map`, `filter`) all work natively.
- **Configurable JSON number semantics:** `Int64IfWholeElseDouble` (default), `PreferInt64ThenUInt64ThenDouble`, or `AlwaysDouble`.
- **Direct CEL → JSON serialization:** `CelJsonWriter.Write(Utf8JsonWriter, CelValue)`, `ToJsonString()`, `ToUtf8JsonBytes()`, and `ToJsonNode()` with canonical RFC 3339 timestamps, Protobuf duration formatting, and zero-alloc base64 bytes.
- **JSON Schema → CEL static type checking:** `JsonSchemaEnv.Create(...)`, `JsonSchemaEnv.Create<T>()` (via .NET 10's `JsonSchemaExporter`, plus AOT-safe `JsonTypeInfo<T>` overloads), and `JsonSchemaTypeProvider` compile Draft-07 / Draft 2020-12 JSON Schemas (including `$ref`/`$defs`, recursive refs, `allOf`, `anyOf`/`oneOf`, `enum`, `additionalProperties`, and optional `format` mapping for `date-time`/`duration`/`byte`) directly into Celly static type declarations.
- **Schema-driven static cost estimation:** `JsonSchemaTypeProvider.CostEstimator` translates JSON Schema `maxLength`/`maxItems`/`maxProperties` bounds into Celly `ICostEstimator` hints for `env.EstimateCost(...)`.
- **`JsonLibrary` CEL extension:** Adds `json.parse(string)` and `json.stringify(dyn)` directly inside CEL expressions.
- **Typed evaluation & streaming helpers:** `EvalJsonBool`, `EvalJsonInt64`, `EvalJsonDouble`, `EvalJsonString`, `FilterJsonArray`, and `FilterJsonLines` (NDJSON streaming with a single reused activation).

## Quick Start

```csharp
using System.Text.Json;
using Celly;
using Celly.Json;

CelProgram program = CelEnv.Default.Compile("user.age >= 18 && 'admin' in user.roles");

using JsonDocument doc = JsonDocument.Parse("""
    { "user": { "age": 32, "roles": ["viewer", "admin"] } }
    """);

// Lazy evaluation directly over JsonDocument (no Dictionary allocation)
bool allowed = program.EvalJsonBool(doc); // true

// Or reuse an activation in hot paths:
var activation = new JsonElementActivation(doc.RootElement);
var hotResult = program.Eval(activation);

// Serialize any CEL result back to JSON:
string jsonOut = hotResult.ToJsonString(); // "true"
```

### Using with `CelEnvSettings.Adapter`

```csharp
CelEnv env = CelEnv.Create(new CelEnvSettings
{
    Adapter = JsonTypeAdapter.Default,
});

CelProgram program = env.Compile("payload.user.name == 'Alice'");
var result = program.Eval(new Dictionary<string, object?>
{
    ["payload"] = doc.RootElement,
});
```

### Static Type Checking with JSON Schema (or C# DTOs)

```csharp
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

var parsed = env.Parse("user.age >= 18 && 'admin' in user.roles");
var check = env.Check(parsed.Ast!); // passes; catches typos like user.ag or type mismatches like user.age == '18'
bool allowed = env.Program(parsed.Ast!).EvalJsonBool(doc);
```

## Benchmarks (`.NET 10.0`, BenchmarkDotNet `MemoryDiagnoser`)

| Benchmark | Mean | Allocated | vs. Naive Eager |
| :--- | ---: | ---: | :--- |
| `Policy_NaiveEagerDictionary` | `19,375.4 ns` | `85,416 B` | Baseline |
| `Policy_CellyJson_EvalJson` | `273.1 ns` | `504 B` | **71× faster**, **169× less alloc** |
| `Policy_CellyJson_ReusableActivation` | `268.6 ns` | `384 B` | **72× faster**, **222× less alloc** |
| `Policy_CellyJson_JsonObject` | `187.2 ns` | `296 B` | **103× faster**, **288× less alloc** |
| `Comprehension100_NaiveEagerDictionary` | `55,508.1 ns` | `214,680 B` | Baseline |
| `Comprehension100_CellyJson_ReusableActivation` | `8,503.5 ns` | `14,992 B` | **6.5× faster**, **14.3× less alloc** |

## Documentation

- Full user guides, examples, and API reference: **[Celly.Json Wiki](https://github.com/bradwestness/Celly.Json/wiki)**
- Release history: **[CHANGELOG.md](https://github.com/bradwestness/Celly.Json/blob/main/CHANGELOG.md)**
- Planned work: **[ROADMAP.md](https://github.com/bradwestness/Celly.Json/blob/main/ROADMAP.md)**

## Build, Test & Benchmark

```bash
dotnet test -c Release
dotnet run --project benchmarks/Celly.Json.Benchmarks/Celly.Json.Benchmarks.csproj -c Release -- --job short --filter "*"
```

## License

Licensed under the [MIT License](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE).
