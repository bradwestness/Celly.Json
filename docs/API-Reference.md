# API Reference

All public types live in the `Celly.Json` namespace.

---

## Configuration

| Type | Description |
| :--- | :--- |
| `CelJsonOptions` | Immutable options: `NumberHandling`, `PropertyNameComparison`, `FieldFormats`. Shared `CelJsonOptions.Default`. |
| `CelJsonNumberHandling` | `Int64IfWholeElseDouble` *(default)*, `PreferInt64ThenUInt64ThenDouble`, `AlwaysDouble`. |
| `JsonStringFormat` | `None`, `DateTime`, `Duration`, `Byte`. |
| `JsonSchemaOptions` | `StrictObjectProperties` *(default `true`)*, `MapFormats` *(default `false`)*. Shared `JsonSchemaOptions.Default`. |

---

## Evaluation & Activations

| Type / Method | Description |
| :--- | :--- |
| `JsonElementActivation` | `IActivation` exposing root `JsonElement` object properties as CEL variables. Supports `.Reset(JsonElement)` and optional `fallback` activation. |
| `JsonNodeActivation` | `IActivation` exposing root `JsonObject` properties as CEL variables. Supports `.Reset(JsonObject)` and optional `fallback` activation. |
| `JsonVariableActivation` | `IActivation` binding a single `JsonElement` (any kind) to a named CEL variable. Supports `.Reset(JsonElement)`. |
| `JsonTypeAdapter` | `ITypeAdapter` that lazily adapts `JsonElement`, `JsonDocument`, and `JsonNode`, delegating all other types to an inner adapter (`NativeTypeAdapter.Instance`). |
| `CelJsonValue.From(...)` | Factory helpers wrapping `JsonElement`, `JsonDocument`, or `JsonNode?` as a lazy `CelValue`. |
| `program.EvalJson(...)` | Extension overloads for `JsonElement`, `JsonDocument`, `JsonObject`, `string`, and `ReadOnlyMemory<byte>`. |
| `program.EvalJsonBool(...)` | Typed `bool` evaluation helper (throws `CelEvaluationException` on error or type mismatch). |
| `program.EvalJsonInt64(...)` | Typed `long` evaluation helper. |
| `program.EvalJsonDouble(...)` | Typed `double` evaluation helper. |
| `program.EvalJsonString(...)` | Typed `string` evaluation helper. |
| `value.AsBool()` / `AsInt64()` / `AsDouble()` / `AsString()` | Typed unwrapping helpers on `CelValue`. |
| `predicate.FilterJsonArray(JsonElement)` | Lazily filters a JSON array of objects, reusing a single `JsonElementActivation`. |
| `predicate.FilterJsonLines(Stream)` | Streams UTF-8 NDJSON, yielding detached `JsonElement` matches with a single reused activation. |
| `predicate.FilterJsonAsync(IAsyncEnumerable<JsonElement>)` | Asynchronously filters a `JsonElement` stream with a single reused `JsonElementActivation`. |
| `predicate.FilterJsonLinesAsync(PipeReader \| Stream)` | Zero-string-allocation async UTF-8 NDJSON filtering yielding detached `JsonElement` clones with `MaxLineBytes` protection. |
| `predicate.FilterAndProjectJsonAsync(...)` / `FilterAndProjectJsonLinesAsync(...)` | Single-pass async filtering and `CelJsonProjector` projection over `IAsyncEnumerable<JsonElement>`, `PipeReader`, or `Stream`. |
| `CelJsonStreaming` | Static async pipeline helpers: `FilterAsync`, `FilterLinesAsync`, `ProjectAsync`, `ProjectLinesAsync`, `WriteNdjsonAsync`, and `WriteJsonArrayAsync` over `IAsyncEnumerable<JsonElement>`, `PipeReader`, `PipeWriter`, and `Stream`. |
| `CelJsonStreamOptions` | Immutable options for `CelJsonStreaming`: `JsonOptions`, `EvalLimits`, `Fallback`, `DocumentOptions`, `WriterOptions`, `MaxLineBytes`, `FlushPerRecord`, `FlushThresholdBytes`. |
| `CelEvaluationException` | Thrown by typed helpers on CEL `ErrorValue` or unexpected return type. |

---

## Lazy Value Wrappers

| Type | Description |
| :--- | :--- |
| `JsonElementObjectValue` | Lazy `CelValue` over `JsonElement` (`Object`). Implements `IStructValue`, `ISizedValue`, `IIndexerValue`, `IContainsTester`, `IIterableValue`. Provides `.Detach()`. |
| `JsonElementListValue` | Lazy `ListValue` over `JsonElement` (`Array`). Provides `.Detach()` and zero-alloc `IContainsTester.Contains`. |
| `JsonNodeObjectValue` | Lazy `CelValue` over `JsonObject`. |
| `JsonNodeListValue` | Lazy `ListValue` over `JsonArray`. |

---

## JSON Schema & Cost Estimation

| Type / Method | Description |
| :--- | :--- |
| `JsonSchemaEnv.Create(...)` | Creates a statically type-checked `CelEnv` from a JSON Schema string, `JsonElement`, `JsonTypeInfo<T>` (AOT-safe), or `T`. |
| `JsonSchemaEnv.CreateForVariable(...)` | Same as `Create`, binding the schema to a single named CEL variable. |
| `JsonSchemaTypeProvider` | `ITypeProvider` compiled from JSON Schema (`FromJson`, `FromSchema`, or AOT-safe `FromTypeInfo<T>`). Exposes `RootType`, `RootDeclarations`, `CostEstimator`, and `CreateJsonOptions(...)`. |
| `JsonSchemaCostEstimator` | `ICostEstimator` populated from JSON Schema `maxLength`/`maxItems`/`maxProperties` bounds. Supports `.ForVariable(string)`. |

---

## Extension Library & Serialization

| Type / Method | Description |
| :--- | :--- |
| `JsonLibrary.Instance` / `JsonLibrary.Create(...)` | `CelLibrary` adding `json.parse(string)` and `json.stringify(dyn)` inside CEL expressions. |
| `CelPartialEvaluator` | Partially evaluates a CEL AST against known runtime context (`Fold`, `CombineAnd`, `CombineOr`) for ABAC-to-SQL pushdown and residual simplification. |
| `CelJsonProjector` / `CelJsonProjectionOptions` | Zero-DOM JSON projection (`WriteProjection`, `WriteArrayProjection`, `ProjectToString`, `ProjectToUtf8Bytes`), PII redaction, and RFC 7396 Merge Patch emission. |
| `CelJsonWriter.Write(Utf8JsonWriter, CelValue)` | Direct, minimal-allocation JSON serialization of any `CelValue`. |
| `value.ToJsonString(JsonWriterOptions)` | Serializes a `CelValue` to a JSON string. |
| `value.ToUtf8JsonBytes(JsonWriterOptions)` | Serializes a `CelValue` to UTF-8 JSON bytes. |
| `value.ToJsonNode()` | Converts a `CelValue` into a `JsonNode?` DOM tree. |

---

## `Celly.Json.AspNetCore`

| Type / Method | Description |
| :--- | :--- |
| `HttpContextActivation` | `IActivation` exposing `request`, `user`, `claims`, `route`, `query`, `headers`, and optional JSON body to CEL expressions. |
| `CelFilter` | Minimal API parameter binder for `?filter=` query strings with optional schema-backed `CelEnv` type-checking (`BindAsync`, `TryParse`, `Empty`) and OpenAPI metadata. |
| `CelOrderBy` / `CelOrderByClauseInfo` | Minimal API parameter binder for AIP-160 `?orderBy=` / `?order_by=` query strings (`BindAsync`, `TryParse`, `Empty`) and OpenAPI metadata. |
| `CelFields` | Minimal API parameter binder for AIP-157 `?fields=` field masks (`BindAsync`, `TryParse`, `Intersect`, `Except`, `ToProjectionOptions`, `ToProjectionOptionsForUser`) and OpenAPI metadata. |
| `CelJsonProjectedHttpResult` / `Results.Extensions.CelProjectedJson(...)` | Zero-DOM `IResult` streaming projected/redacted JSON objects or arrays directly to `HttpResponse.BodyWriter`. |
| `CelCostLimitFilter` / `.WithCelCostLimit(...)` | Endpoint filter enforcing static CEL cost budgets (`422 Unprocessable Entity` RFC 9457 `ProblemDetails`). |
| `CelProblemDetailsFilter` / `.WithCelProblemDetails()` | Endpoint filter converting CEL binding, evaluation, and query translation errors into RFC 9457 `400 Bad Request` `ProblemDetails` responses. |
| `CelProgramCache` | Thread-safe LRU cache for compiled `CelProgram` instances with lock-free reads and non-blocking background eviction. |
| `CellyAspNetCoreTelemetry` | OpenTelemetry-compatible `Meter` and `ActivitySource` for compilation, evaluation, and authorization metrics/traces. |

---

## `Celly.Json.Query`

| Type / Method | Description |
| :--- | :--- |
| `CelSqlQueryTranslator` | Translates CEL filter ASTs, partial-evaluated policies (`TranslatePartial`), AIP-157 `SELECT` masks (`TranslateSelect`), AIP-160 `orderBy` strings (`TranslateOrderBy`), and keyset pagination cursors (`TranslateKeyset`) into parameterized SQL. |
| `CelSqlQuery` / `CelKeysetDirection` | Parameterized SQL predicate (`WhereClause`, `Parameters`, `ToSelectSql`, `CombineAnd`) and keyset pagination direction (`After`, `Before`). |
| `CelQueryDialects` | Built-in dialects: `PostgresJsonb`, `PostgresJsonbGin` (`@>` GIN containment), `SqlServer`, `Sqlite`, `MySql`, `Cosmos`. |
| `MongoFilterTranslator` | Translates CEL expressions into parameterized MongoDB filter JSON documents. |
| `CelLinqExpressionTranslator` / `WhereCel` / `OrderByCel` / `ThenByCel` | Compiles CEL filters and AIP-160 ordering into `Expression<Func<T, bool>>` / `IQueryable<T>` pushdown expressions. |
| `CelLinqMapping<T>` / `CelFieldMapping` | Immutable, copy-on-write field name mapping (plus `[CelPropertyName]` and `[CelIgnore]` attributes). |
| `CelQueryPolicy` | Security guardrails restricting allowed/denied fields, max AST depth/nodes, and permitted operators. |
| `CelQueryCache` | Lock-free-read LRU cache for translated queries and compiled LINQ expressions (`CelQueryCache.Default`, `CelQueryCache.Disabled`). |
