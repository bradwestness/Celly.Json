using System.Buffers;
using System.Text;
using System.Text.Json;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Options controlling zero-DOM JSON projection, field-mask filtering, PII redaction,
/// and CEL-computed field injection in <see cref="CelJsonProjector"/>.
/// </summary>
public sealed class CelJsonProjectionOptions
{
    /// <summary>
    /// Gets an optional list of dotted field paths to include (AIP-157 style, e.g., <c>"id"</c>, <c>"user.name"</c>, <c>"items.price"</c>).
    /// When <see langword="null"/> or empty, all properties from the source object are included unless omitted by redaction.
    /// </summary>
    public IReadOnlyList<string>? IncludePaths { get; init; }

    /// <summary>
    /// Gets an optional set of dotted field paths to redact (e.g., <c>"user.ssn"</c>, <c>"payment.cardNumber"</c>).
    /// </summary>
    public IReadOnlySet<string>? RedactPaths { get; init; }

    /// <summary>
    /// Gets the replacement string written for redacted fields when <see cref="OmitRedacted"/> is <see langword="false"/>.
    /// Defaults to <c>"[REDACTED]"</c>. Set to <see langword="null"/> to write JSON <c>null</c> instead.
    /// </summary>
    public string? RedactionReplacement { get; init; } = "[REDACTED]";

    /// <summary>
    /// Gets whether redacted fields should be omitted entirely instead of replaced with <see cref="RedactionReplacement"/>.
    /// </summary>
    public bool OmitRedacted { get; init; }

    /// <summary>
    /// Gets optional computed output fields evaluated via CEL against the source document and written directly to the output object.
    /// </summary>
    public IReadOnlyDictionary<string, CelProgram>? ComputedFields { get; init; }

    /// <summary>
    /// Gets optional <see cref="CelJsonOptions"/> used when binding the source JSON for <see cref="ComputedFields"/>.
    /// </summary>
    public CelJsonOptions? JsonOptions { get; init; }

    /// <summary>
    /// Gets optional <see cref="EvalLimits"/> enforced when evaluating <see cref="ComputedFields"/>.
    /// </summary>
    public EvalLimits? EvalLimits { get; init; }
}

/// <summary>
/// Zero-DOM JSON projector, redactor, and RFC 7396 Merge Patch emitter that evaluates CEL expressions
/// and streams results directly to <see cref="Utf8JsonWriter"/> without intermediate <see cref="System.Text.Json.Nodes.JsonNode"/> trees.
/// </summary>
public static class CelJsonProjector
{
    private const int MaxPooledBufferCapacity = 64 * 1024;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;

    /// <summary>
    /// Projects, redacts, and augments <paramref name="source"/> according to <paramref name="options"/>,
    /// writing the result directly to <paramref name="writer"/>.
    /// </summary>
    public static void WriteProjection(Utf8JsonWriter writer, JsonElement source, CelJsonProjectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(options);

        if (source.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("JSON projection requires a JSON object root.", nameof(source));
        }

        PathNode? includeTree = BuildPathTree(options.IncludePaths);
        PathNode? redactTree = BuildPathTree(options.RedactPaths);

        writer.WriteStartObject();
        WriteProjectedObjectProperties(writer, source, includeTree, redactTree, options);
        WriteComputedFields(writer, source, options);
        writer.WriteEndObject();
    }

    /// <summary>
    /// Projects, redacts, and augments each JSON object element of <paramref name="sourceArray"/> according to
    /// <paramref name="options"/>, writing the resulting JSON array directly to <paramref name="writer"/>.
    /// Non-object array elements are written unchanged.
    /// </summary>
    public static void WriteArrayProjection(Utf8JsonWriter writer, JsonElement sourceArray, CelJsonProjectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(options);

        if (sourceArray.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("JSON array projection requires a JSON array root.", nameof(sourceArray));
        }

        PathNode? includeTree = BuildPathTree(options.IncludePaths);
        PathNode? redactTree = BuildPathTree(options.RedactPaths);

        writer.WriteStartArray();
        foreach (JsonElement item in sourceArray.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                WriteProjectedObjectProperties(writer, item, includeTree, redactTree, options);
                WriteComputedFields(writer, item, options);
                writer.WriteEndObject();
            }
            else
            {
                item.WriteTo(writer);
            }
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// Projects, redacts, and augments <paramref name="source"/> according to <paramref name="options"/>
    /// and returns the resulting JSON string.
    /// </summary>
    public static string ProjectToString(
        JsonElement source,
        CelJsonProjectionOptions options,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                WriteProjection(writer, source, options);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    /// <summary>
    /// Projects, redacts, and augments <paramref name="source"/> according to <paramref name="options"/>
    /// and returns the resulting UTF-8 JSON bytes.
    /// </summary>
    public static byte[] ProjectToUtf8Bytes(
        JsonElement source,
        CelJsonProjectionOptions options,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                WriteProjection(writer, source, options);
            }

            return buffer.WrittenSpan.ToArray();
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    /// <summary>
    /// Evaluates <paramref name="fieldExpressions"/> against <paramref name="source"/> and writes an
    /// RFC 7396 JSON Merge Patch directly to <paramref name="writer"/>, emitting only keys whose evaluated
    /// values differ from <paramref name="source"/> plus <c>null</c> entries for any <paramref name="removeFields"/>.
    /// </summary>
    public static void WriteMergePatch(
        Utf8JsonWriter writer,
        JsonElement source,
        IReadOnlyDictionary<string, CelProgram> fieldExpressions,
        IReadOnlyCollection<string>? removeFields = null,
        CelJsonOptions? jsonOptions = null,
        EvalLimits? evalLimits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(fieldExpressions);

        if (source.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("RFC 7396 merge patch requires a JSON object root.", nameof(source));
        }

        var activation = new JsonElementActivation(source, jsonOptions);
        writer.WriteStartObject();

        foreach (KeyValuePair<string, CelProgram> entry in fieldExpressions)
        {
            CelValue evaluated = evalLimits is null
                ? entry.Value.Eval(activation)
                : entry.Value.Eval(activation, evalLimits);

            if (evaluated is ErrorValue err)
            {
                throw new CelEvaluationException($"CEL merge patch expression for '{entry.Key}' failed: {err.Message}");
            }

            if (source.TryGetProperty(entry.Key, out JsonElement existing) && ValueEqualsJsonElement(evaluated, existing))
            {
                continue;
            }

            writer.WritePropertyName(entry.Key);
            CelJsonWriter.Write(writer, evaluated);
        }

        if (removeFields is not null)
        {
            foreach (string field in removeFields)
            {
                if (!fieldExpressions.ContainsKey(field) && source.TryGetProperty(field, out _))
                {
                    writer.WriteNull(field);
                }
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Evaluates <paramref name="fieldExpressions"/> against <paramref name="source"/> and returns an
    /// RFC 7396 JSON Merge Patch string.
    /// </summary>
    public static string CreateMergePatchString(
        JsonElement source,
        IReadOnlyDictionary<string, CelProgram> fieldExpressions,
        IReadOnlyCollection<string>? removeFields = null,
        CelJsonOptions? jsonOptions = null,
        EvalLimits? evalLimits = null,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(fieldExpressions);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                WriteMergePatch(writer, source, fieldExpressions, removeFields, jsonOptions, evalLimits);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    private static void WriteProjectedObjectProperties(
        Utf8JsonWriter writer,
        JsonElement obj,
        PathNode? includeNode,
        PathNode? redactNode,
        CelJsonProjectionOptions options)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            PathNode? childInclude = null;
            if (includeNode is not null && !includeNode.IsLeaf)
            {
                if (includeNode.Children is null || !includeNode.Children.TryGetValue(prop.Name, out childInclude))
                {
                    continue;
                }
            }

            PathNode? childRedact = null;
            if (redactNode?.Children is not null)
            {
                redactNode.Children.TryGetValue(prop.Name, out childRedact);
            }

            if (childRedact is { IsLeaf: true })
            {
                if (!options.OmitRedacted)
                {
                    writer.WritePropertyName(prop.Name);
                    WriteRedactedValue(writer, options);
                }

                continue;
            }

            writer.WritePropertyName(prop.Name);
            WriteProjectedValue(writer, prop.Value, childInclude, childRedact, options);
        }
    }

    private static void WriteProjectedValue(
        Utf8JsonWriter writer,
        JsonElement value,
        PathNode? includeNode,
        PathNode? redactNode,
        CelJsonProjectionOptions options)
    {
        bool needsSubProjection = (includeNode is not null && !includeNode.IsLeaf) || redactNode is not null;
        if (!needsSubProjection)
        {
            value.WriteTo(writer);
            return;
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            WriteProjectedObjectProperties(writer, value, includeNode, redactNode, options);
            writer.WriteEndObject();
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (JsonElement item in value.EnumerateArray())
            {
                WriteProjectedValue(writer, item, includeNode, redactNode, options);
            }

            writer.WriteEndArray();
            return;
        }

        value.WriteTo(writer);
    }

    private static void WriteComputedFields(Utf8JsonWriter writer, JsonElement source, CelJsonProjectionOptions options)
    {
        if (options.ComputedFields is null || options.ComputedFields.Count == 0)
        {
            return;
        }

        var activation = new JsonElementActivation(source, options.JsonOptions);
        foreach (KeyValuePair<string, CelProgram> entry in options.ComputedFields)
        {
            CelValue evaluated = options.EvalLimits is null
                ? entry.Value.Eval(activation)
                : entry.Value.Eval(activation, options.EvalLimits);

            if (evaluated is ErrorValue err)
            {
                throw new CelEvaluationException($"CEL projection expression for '{entry.Key}' failed: {err.Message}");
            }

            writer.WritePropertyName(entry.Key);
            CelJsonWriter.Write(writer, evaluated);
        }
    }

    private static void WriteRedactedValue(Utf8JsonWriter writer, CelJsonProjectionOptions options)
    {
        if (options.RedactionReplacement is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(options.RedactionReplacement);
        }
    }

    private static bool ValueEqualsJsonElement(CelValue value, JsonElement existing)
    {
        return value switch
        {
            NullValue => existing.ValueKind == JsonValueKind.Null,
            BoolValue b => existing.ValueKind == (b.Value ? JsonValueKind.True : JsonValueKind.False),
            StringValue s => existing.ValueKind == JsonValueKind.String && existing.ValueEquals(s.Value),
            IntValue i => existing.ValueKind == JsonValueKind.Number && existing.TryGetInt64(out long l) && l == i.Value,
            UintValue u => existing.ValueKind == JsonValueKind.Number && existing.TryGetUInt64(out ulong ul) && ul == u.Value,
            DoubleValue d => existing.ValueKind == JsonValueKind.Number && existing.TryGetDouble(out double dbl) && dbl.Equals(d.Value),
            _ => false,
        };
    }

    private static PathNode? BuildPathTree(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return null;
        }

        PathNode? root = null;
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            root ??= new PathNode();
            PathNode current = root;
            string[] segments = raw.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                current.Children ??= new Dictionary<string, PathNode>(StringComparer.Ordinal);
                if (!current.Children.TryGetValue(segments[i], out PathNode? next))
                {
                    next = new PathNode();
                    current.Children[segments[i]] = next;
                }

                current = next;
            }

            current.IsLeaf = true;
        }

        return root;
    }

    private static ArrayBufferWriter<byte> RentBuffer()
    {
        ArrayBufferWriter<byte>? buf = t_buffer;
        if (buf is null)
        {
            return new ArrayBufferWriter<byte>(256);
        }

        t_buffer = null;
        buf.ResetWrittenCount();
        return buf;
    }

    private static void ReturnBuffer(ArrayBufferWriter<byte> buffer)
    {
        if (buffer.Capacity <= MaxPooledBufferCapacity)
        {
            buffer.ResetWrittenCount();
            t_buffer = buffer;
        }
    }

    private sealed class PathNode
    {
        public bool IsLeaf { get; set; }

        public Dictionary<string, PathNode>? Children { get; set; }
    }
}
