using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Factory helpers for creating lazy CEL values from <see cref="System.Text.Json"/> types.
/// </summary>
public static class CelJsonValue
{
    /// <summary>
    /// Wraps a <see cref="JsonElement"/> as a lazy <see cref="CelValue"/>.
    /// </summary>
    public static CelValue From(JsonElement element, CelJsonOptions? options = null)
        => JsonElementConverter.ToCelValue(in element, options ?? CelJsonOptions.Default);

    /// <summary>
    /// Wraps a <see cref="JsonDocument"/>'s root element as a lazy <see cref="CelValue"/>.
    /// </summary>
    public static CelValue From(JsonDocument document, CelJsonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonElementConverter.ToCelValue(document.RootElement, options ?? CelJsonOptions.Default);
    }

    /// <summary>
    /// Wraps a <see cref="JsonNode"/> as a lazy <see cref="CelValue"/>.
    /// </summary>
    public static CelValue From(JsonNode? node, CelJsonOptions? options = null)
        => JsonNodeConverter.ToCelValue(node, options ?? CelJsonOptions.Default);
}

/// <summary>
/// Ergonomic evaluation extensions on <see cref="CelProgram"/> for <see cref="System.Text.Json"/> inputs.
/// </summary>
public static class CelJsonExtensions
{
    /// <summary>
    /// Evaluates <paramref name="program"/> with top-level properties of <paramref name="root"/>
    /// exposed as CEL variables, without allocating intermediate dictionaries or lists.
    /// </summary>
    public static CelValue EvalJson(
        this CelProgram program,
        JsonElement root,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        var activation = new JsonElementActivation(root, options, fallback);
        return limits is null ? program.Eval(activation) : program.Eval(activation, limits);
    }

    /// <summary>
    /// Evaluates <paramref name="program"/> with top-level properties of <paramref name="document"/>
    /// exposed as CEL variables.
    /// </summary>
    public static CelValue EvalJson(
        this CelProgram program,
        JsonDocument document,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return program.EvalJson(document.RootElement, options, limits, fallback);
    }

    /// <summary>
    /// Evaluates <paramref name="program"/> with top-level properties of <paramref name="root"/>
    /// exposed as CEL variables.
    /// </summary>
    public static CelValue EvalJson(
        this CelProgram program,
        JsonObject root,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        var activation = new JsonNodeActivation(root, options, fallback);
        return limits is null ? program.Eval(activation) : program.Eval(activation, limits);
    }

    /// <summary>
    /// Parses <paramref name="json"/> into a <see cref="JsonDocument"/>, evaluates <paramref name="program"/>
    /// against its root object, and safely detaches any JSON-backed return value before disposing the document.
    /// </summary>
    public static CelValue EvalJson(
        this CelProgram program,
        string json,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        JsonDocumentOptions documentOptions = default,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(json);

        using JsonDocument doc = JsonDocument.Parse(json, documentOptions);
        CelValue result = program.EvalJson(doc.RootElement, options, limits, fallback);
        return JsonElementConverter.Detach(result);
    }

    /// <summary>
    /// Parses <paramref name="utf8Json"/> into a <see cref="JsonDocument"/>, evaluates <paramref name="program"/>
    /// against its root object, and safely detaches any JSON-backed return value before disposing the document.
    /// </summary>
    public static CelValue EvalJson(
        this CelProgram program,
        ReadOnlyMemory<byte> utf8Json,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        JsonDocumentOptions documentOptions = default,
        IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(program);

        using JsonDocument doc = JsonDocument.Parse(utf8Json, documentOptions);
        CelValue result = program.EvalJson(doc.RootElement, options, limits, fallback);
        return JsonElementConverter.Detach(result);
    }
}
