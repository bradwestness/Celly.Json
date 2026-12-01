# Serializing CEL Results

`CelJsonWriter` serializes any `CelValue` back to JSON with minimal allocations — supporting direct streaming to `Utf8JsonWriter`, JSON strings, UTF-8 byte arrays, and `JsonNode` DOM trees.

---

## Usage

### Direct `Utf8JsonWriter` (Zero Intermediate String Allocation)

```csharp
CelValue result = program.EvalJson(doc);

using var writer = new Utf8JsonWriter(outputStream);
CelJsonWriter.Write(writer, result);
writer.Flush();
```

### String, UTF-8 Bytes, or `JsonNode`

```csharp
string json = result.ToJsonString();
string prettyJson = result.ToJsonString(new JsonWriterOptions { Indented = true });
byte[] utf8Bytes = result.ToUtf8JsonBytes();
JsonNode? dom = result.ToJsonNode();
```

---

## CEL → JSON Type Mapping

`CelJsonWriter` follows Protobuf/CEL's canonical JSON representation:

| CEL Type | JSON Output | Notes |
| :--- | :--- | :--- |
| `NullValue` | `null` | |
| `BoolValue` | `true` / `false` | |
| `IntValue` | JSON number | Written via `WriteNumberValue(long)` |
| `UintValue` | JSON number | Written via `WriteNumberValue(ulong)` |
| `DoubleValue` | JSON number or string | `NaN` → `"NaN"`, `+∞` → `"Infinity"`, `-∞` → `"-Infinity"` |
| `StringValue` | JSON string | |
| `BytesValue` | Base64 JSON string | Zero-alloc `WriteBase64StringValue(ReadOnlySpan<byte>)` |
| `TimestampValue` | RFC 3339 string | e.g., `"2023-11-14T22:13:20Z"` |
| `DurationValue` | Protobuf duration string | Stack-formatted `Span<char>`, e.g., `"1.5s"`, `"-0.25s"` |
| `EnumValue` | JSON integer | Numeric enum value |
| `OptionalValue` | Inner value or `null` | `optional.none()` serializes as `null` |
| `JsonElementObjectValue` / `JsonElementListValue` | Raw pass-through | Uses `JsonElement.WriteTo(writer)` directly (zero re-encoding) |
| `ListValue` | JSON array | Recursively serializes elements |
| `MapValue` | JSON object | String, int, uint, and bool keys formatted directly |
| `ErrorValue` / `UnknownValue` | Throws `InvalidOperationException` | Check `result.IsError` first if errors are expected |

## Zero-DOM JSON Projection, Redaction & Merge Patches

`CelJsonProjector` streams field-mask projections, PII redactions, CEL-computed fields, and RFC 7396 JSON Merge Patches directly into `Utf8JsonWriter` without building intermediate `JsonNode` trees:

```csharp
using var doc = JsonDocument.Parse(json);

string projected = CelJsonProjector.ProjectToString(doc.RootElement, new CelJsonProjectionOptions
{
    IncludePaths = ["id", "user.name", "user.ssn", "items.sku"],
    RedactPaths = new HashSet<string> { "user.ssn" },
    ComputedFields = new Dictionary<string, CelProgram>
    {
        ["isHighValue"] = CelEnv.Default.Compile("total >= 100.0"),
    },
});

// Emit an RFC 7396 JSON Merge Patch containing only changed fields and explicit removals
string patch = CelJsonProjector.CreateMergePatchString(
    doc.RootElement,
    new Dictionary<string, CelProgram>
    {
        ["status"] = CelEnv.Default.Compile("'shipped'"),
    },
    removeFields: ["internalNotes"]);
```
