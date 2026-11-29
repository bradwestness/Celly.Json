using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Exception thrown when a typed CEL evaluation helper encounters a CEL <see cref="ErrorValue"/>
/// or an unexpected return type.
/// </summary>
public sealed class CelEvaluationException : InvalidOperationException
{
    /// <summary>
    /// Creates a new <see cref="CelEvaluationException"/> with the specified message.
    /// </summary>
    public CelEvaluationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Typed convenience evaluation and low-allocation batch/stream helpers on <see cref="CelProgram"/>.
/// </summary>
public static class CelJsonResultExtensions
{
    /// <summary>
    /// Unwraps a <see cref="CelValue"/> as <see cref="bool"/>, throwing <see cref="CelEvaluationException"/>
    /// if the value is an <see cref="ErrorValue"/> or not a <see cref="BoolValue"/>.
    /// </summary>
    public static bool AsBool(this CelValue value) => value switch
    {
        BoolValue b => b.Value,
        ErrorValue err => throw new CelEvaluationException($"CEL evaluation error: {err.Message}"),
        _ => throw new CelEvaluationException($"Expected CEL bool result, got {value.Type.Name}."),
    };

    /// <summary>
    /// Unwraps a <see cref="CelValue"/> as <see cref="long"/>, throwing <see cref="CelEvaluationException"/>
    /// on error or type mismatch.
    /// </summary>
    public static long AsInt64(this CelValue value) => value switch
    {
        IntValue i => i.Value,
        ErrorValue err => throw new CelEvaluationException($"CEL evaluation error: {err.Message}"),
        _ => throw new CelEvaluationException($"Expected CEL int result, got {value.Type.Name}."),
    };

    /// <summary>
    /// Unwraps a <see cref="CelValue"/> as <see cref="double"/> (accepting <see cref="DoubleValue"/> or <see cref="IntValue"/>),
    /// throwing <see cref="CelEvaluationException"/> on error or type mismatch.
    /// </summary>
    public static double AsDouble(this CelValue value) => value switch
    {
        DoubleValue d => d.Value,
        IntValue i => i.Value,
        ErrorValue err => throw new CelEvaluationException($"CEL evaluation error: {err.Message}"),
        _ => throw new CelEvaluationException($"Expected CEL double result, got {value.Type.Name}."),
    };

    /// <summary>
    /// Unwraps a <see cref="CelValue"/> as <see cref="string"/>, throwing <see cref="CelEvaluationException"/>
    /// on error or type mismatch.
    /// </summary>
    public static string AsString(this CelValue value) => value switch
    {
        StringValue s => s.Value,
        ErrorValue err => throw new CelEvaluationException($"CEL evaluation error: {err.Message}"),
        _ => throw new CelEvaluationException($"Expected CEL string result, got {value.Type.Name}."),
    };

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonElement"/> and returns a <see cref="bool"/>.</summary>
    public static bool EvalJsonBool(this CelProgram program, JsonElement root, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(root, options, limits, fallback).AsBool();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonDocument"/> and returns a <see cref="bool"/>.</summary>
    public static bool EvalJsonBool(this CelProgram program, JsonDocument document, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(document, options, limits, fallback).AsBool();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonObject"/> and returns a <see cref="bool"/>.</summary>
    public static bool EvalJsonBool(this CelProgram program, JsonObject root, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(root, options, limits, fallback).AsBool();

    /// <summary>Evaluates <paramref name="program"/> against a JSON string and returns a <see cref="bool"/>.</summary>
    public static bool EvalJsonBool(this CelProgram program, string json, CelJsonOptions? options = null, EvalLimits? limits = null, JsonDocumentOptions documentOptions = default, IActivation? fallback = null)
        => program.EvalJson(json, options, limits, documentOptions, fallback).AsBool();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonElement"/> and returns a <see cref="long"/>.</summary>
    public static long EvalJsonInt64(this CelProgram program, JsonElement root, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(root, options, limits, fallback).AsInt64();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonDocument"/> and returns a <see cref="long"/>.</summary>
    public static long EvalJsonInt64(this CelProgram program, JsonDocument document, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(document, options, limits, fallback).AsInt64();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonElement"/> and returns a <see cref="double"/>.</summary>
    public static double EvalJsonDouble(this CelProgram program, JsonElement root, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(root, options, limits, fallback).AsDouble();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonDocument"/> and returns a <see cref="double"/>.</summary>
    public static double EvalJsonDouble(this CelProgram program, JsonDocument document, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(document, options, limits, fallback).AsDouble();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonElement"/> and returns a <see cref="string"/>.</summary>
    public static string EvalJsonString(this CelProgram program, JsonElement root, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(root, options, limits, fallback).AsString();

    /// <summary>Evaluates <paramref name="program"/> against a <see cref="JsonDocument"/> and returns a <see cref="string"/>.</summary>
    public static string EvalJsonString(this CelProgram program, JsonDocument document, CelJsonOptions? options = null, EvalLimits? limits = null, IActivation? fallback = null)
        => program.EvalJson(document, options, limits, fallback).AsString();

    /// <summary>
    /// Lazily filters a JSON array of objects using a boolean CEL predicate, reusing a single
    /// <see cref="JsonElementActivation"/> across every element for minimal allocations.
    /// </summary>
    public static IEnumerable<JsonElement> FilterJsonArray(
        this CelProgram predicate,
        JsonElement array,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (array.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException($"Expected JsonValueKind.Array, got {array.ValueKind}.", nameof(array));
        }

        return FilterCore(predicate, array, options, limits, fallback);

        static IEnumerable<JsonElement> FilterCore(
            CelProgram prog,
            JsonElement arr,
            CelJsonOptions? opts,
            EvalLimits? lim,
            IActivation? fb)
        {
            JsonElementActivation? activation = null;
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (activation is null)
                {
                    activation = new JsonElementActivation(item, opts, fb);
                }
                else
                {
                    activation.Reset(item);
                }

                CelValue res = lim is null ? prog.Eval(activation) : prog.Eval(activation, lim);
                if (res.AsBool())
                {
                    yield return item;
                }
            }
        }
    }

    /// <summary>
    /// Streams newline-delimited JSON (NDJSON) objects from <paramref name="utf8Ndjson"/>,
    /// yielding detached <see cref="JsonElement"/> records matching <paramref name="predicate"/>
    /// while reusing a single <see cref="JsonElementActivation"/> across all lines.
    /// </summary>
    public static IEnumerable<JsonElement> FilterJsonLines(
        this CelProgram predicate,
        Stream utf8Ndjson,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        JsonDocumentOptions documentOptions = default,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(utf8Ndjson);

        return FilterLinesCore(predicate, utf8Ndjson, options, limits, documentOptions, fallback);

        static IEnumerable<JsonElement> FilterLinesCore(
            CelProgram prog,
            Stream stream,
            CelJsonOptions? opts,
            EvalLimits? lim,
            JsonDocumentOptions docOpts,
            IActivation? fb)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            JsonElementActivation? activation = null;

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using JsonDocument doc = JsonDocument.Parse(line, docOpts);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (activation is null)
                {
                    activation = new JsonElementActivation(root, opts, fb);
                }
                else
                {
                    activation.Reset(root);
                }

                CelValue res = lim is null ? prog.Eval(activation) : prog.Eval(activation, lim);
                if (res.AsBool())
                {
                    yield return root.Clone();
                }
            }
        }
    }
}
