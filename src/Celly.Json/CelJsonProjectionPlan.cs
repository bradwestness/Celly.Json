using System.Text.Json;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Pre-compiled projection plan built once from <see cref="CelJsonProjectionOptions"/> so path trees
/// and <see cref="JsonElementActivation"/> instances are reused across batch arrays and async streams.
/// </summary>
internal sealed class CelJsonProjectionPlan
{
    private readonly PathNode? _includeTree;
    private readonly PathNode? _redactTree;

    public CelJsonProjectionPlan(CelJsonProjectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _includeTree = BuildPathTree(options.IncludePaths);
        _redactTree = BuildPathTree(options.RedactPaths);
    }

    public CelJsonProjectionOptions Options { get; }

    public bool HasComputedFields => Options.ComputedFields is { Count: > 0 };

    public void WriteObject(Utf8JsonWriter writer, JsonElement source, JsonElementActivation? boundActivation = null)
    {
        writer.WriteStartObject();
        WriteProjectedObjectProperties(writer, source, _includeTree, _redactTree);
        WriteComputedFields(writer, source, boundActivation);
        writer.WriteEndObject();
    }

    public void WriteArray(Utf8JsonWriter writer, JsonElement sourceArray)
    {
        JsonElementActivation? activation = null;
        bool hasComputed = HasComputedFields;

        writer.WriteStartArray();
        foreach (JsonElement item in sourceArray.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (hasComputed)
                {
                    if (activation is null)
                    {
                        activation = new JsonElementActivation(item, Options.JsonOptions);
                    }
                    else
                    {
                        activation.Reset(item);
                    }
                }

                WriteObject(writer, item, activation);
            }
            else
            {
                item.WriteTo(writer);
            }
        }

        writer.WriteEndArray();
    }

    private void WriteProjectedObjectProperties(
        Utf8JsonWriter writer,
        JsonElement obj,
        PathNode? includeNode,
        PathNode? redactNode)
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
                if (!Options.OmitRedacted)
                {
                    writer.WritePropertyName(prop.Name);
                    WriteRedactedValue(writer);
                }

                continue;
            }

            writer.WritePropertyName(prop.Name);
            WriteProjectedValue(writer, prop.Value, childInclude, childRedact);
        }
    }

    private void WriteProjectedValue(
        Utf8JsonWriter writer,
        JsonElement value,
        PathNode? includeNode,
        PathNode? redactNode)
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
            WriteProjectedObjectProperties(writer, value, includeNode, redactNode);
            writer.WriteEndObject();
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (JsonElement item in value.EnumerateArray())
            {
                WriteProjectedValue(writer, item, includeNode, redactNode);
            }

            writer.WriteEndArray();
            return;
        }

        value.WriteTo(writer);
    }

    private void WriteComputedFields(Utf8JsonWriter writer, JsonElement source, JsonElementActivation? boundActivation)
    {
        if (Options.ComputedFields is null || Options.ComputedFields.Count == 0)
        {
            return;
        }

        JsonElementActivation activation = boundActivation ?? new JsonElementActivation(source, Options.JsonOptions);
        foreach (KeyValuePair<string, CelProgram> entry in Options.ComputedFields)
        {
            CelValue evaluated = Options.EvalLimits is null
                ? entry.Value.Eval(activation)
                : entry.Value.Eval(activation, Options.EvalLimits);

            if (evaluated is ErrorValue err)
            {
                throw new CelEvaluationException($"CEL projection expression for '{entry.Key}' failed: {err.Message}");
            }

            writer.WritePropertyName(entry.Key);
            CelJsonWriter.Write(writer, evaluated);
        }
    }

    private void WriteRedactedValue(Utf8JsonWriter writer)
    {
        if (Options.RedactionReplacement is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(Options.RedactionReplacement);
        }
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

    private sealed class PathNode
    {
        public bool IsLeaf { get; set; }

        public Dictionary<string, PathNode>? Children { get; set; }
    }
}
