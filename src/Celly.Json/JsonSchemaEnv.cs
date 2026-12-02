using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Celly.Checking;
using Celly.Providers;

namespace Celly.Json;

/// <summary>
/// Convenience factory for creating a statically type-checked <see cref="CelEnv"/>
/// directly from a JSON Schema or a .NET type (via <see cref="JsonSchemaExporter"/>).
/// </summary>
public static class JsonSchemaEnv
{
    [RequiresUnreferencedCode("Uses DefaultJsonTypeInfoResolver for reflection-based JSON Schema export.")]
    [RequiresDynamicCode("Uses DefaultJsonTypeInfoResolver for reflection-based JSON Schema export.")]
    private static JsonSerializerOptions GetDefaultExportOptions() => DefaultExportOptionsHolder.Instance.Value;

    private static class DefaultExportOptionsHolder
    {
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only accessed from GetDefaultExportOptions which is annotated with RequiresUnreferencedCode.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only accessed from GetDefaultExportOptions which is annotated with RequiresDynamicCode.")]
        internal static readonly Lazy<JsonSerializerOptions> Instance = new(() =>
        {
            var options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            };
            options.MakeReadOnly();
            return options;
        });
    }
    /// <summary>
    /// Creates a <see cref="CelEnv"/> where the root JSON Schema object's properties are
    /// declared as statically typed top-level CEL variables (pairs with <see cref="JsonElementActivation"/>
    /// and <c>program.EvalJson(...)</c>).
    /// </summary>
    public static CelEnv Create(
        string jsonSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(jsonSchema);
        using JsonDocument doc = JsonDocument.Parse(jsonSchema);
        return Create(doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }

    /// <summary>
    /// Creates a <see cref="CelEnv"/> where the root JSON Schema object's properties are
    /// declared as statically typed top-level CEL variables.
    /// </summary>
    public static CelEnv Create(
        JsonElement rootSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        var provider = JsonSchemaTypeProvider.FromSchema(rootSchema, jsonOptions, schemaOptions, fallbackTypeProvider);
        CelJsonOptions effectiveJsonOptions = provider.CreateJsonOptions(jsonOptions);
        return CelEnv.Create(new CelEnvSettings
        {
            TypeProvider = provider,
            Adapter = new JsonTypeAdapter(effectiveJsonOptions),
            Declarations = provider.RootDeclarations,
            Libraries = libraries ?? [],
            EnableOptionalSyntax = enableOptionalSyntax,
        });
    }

    /// <summary>
    /// NativeAOT-safe overload that exports a JSON Schema from a source-generated <see cref="JsonTypeInfo{T}"/>
    /// and creates a statically type-checked <see cref="CelEnv"/> exposing <typeparamref name="T"/>'s JSON properties
    /// as top-level CEL variables.
    /// </summary>
    public static CelEnv Create<T>(
        JsonTypeInfo<T> typeInfo,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        JsonNode schemaNode = JsonSchemaExporter.GetJsonSchemaAsNode(typeInfo);
        using JsonDocument doc = JsonDocument.Parse(schemaNode.ToJsonString());
        return Create(doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }

    /// <summary>
    /// Exports a JSON Schema from <typeparamref name="T"/> using <see cref="JsonSchemaExporter"/>
    /// and creates a statically type-checked <see cref="CelEnv"/> exposing <typeparamref name="T"/>'s JSON properties
    /// as top-level CEL variables.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JsonSerializerOptions to export JSON Schema. Use the JsonTypeInfo<T> overload for NativeAOT.")]
    [RequiresDynamicCode("Uses reflection-based JsonSerializerOptions to export JSON Schema. Use the JsonTypeInfo<T> overload for NativeAOT.")]
    public static CelEnv Create<T>(
        JsonSerializerOptions? serializerOptions = null,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        JsonSerializerOptions effectiveSerializerOptions = serializerOptions ?? GetDefaultExportOptions();
        JsonNode schemaNode = JsonSchemaExporter.GetJsonSchemaAsNode(effectiveSerializerOptions, typeof(T));
        using JsonDocument doc = JsonDocument.Parse(schemaNode.ToJsonString());
        return Create(doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }

    /// <summary>
    /// Creates a <see cref="CelEnv"/> where the entire JSON Schema is bound to a single statically typed
    /// CEL variable (e.g., <c>payload</c> or <c>doc</c>; pairs with <see cref="JsonVariableActivation"/>).
    /// </summary>
    public static CelEnv CreateForVariable(
        string variableName,
        string jsonSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        ArgumentNullException.ThrowIfNull(jsonSchema);
        using JsonDocument doc = JsonDocument.Parse(jsonSchema);
        return CreateForVariable(variableName, doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }

    /// <summary>
    /// Creates a <see cref="CelEnv"/> where the entire JSON Schema is bound to a single statically typed
    /// CEL variable.
    /// </summary>
    public static CelEnv CreateForVariable(
        string variableName,
        JsonElement rootSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        var provider = JsonSchemaTypeProvider.FromSchema(rootSchema, jsonOptions, schemaOptions, fallbackTypeProvider);
        CelJsonOptions effectiveJsonOptions = provider.CreateJsonOptions(jsonOptions);
        return CelEnv.Create(new CelEnvSettings
        {
            TypeProvider = provider,
            Adapter = new JsonTypeAdapter(effectiveJsonOptions),
            Declarations = [new VariableDecl(variableName, provider.RootType)],
            Libraries = libraries ?? [],
            EnableOptionalSyntax = enableOptionalSyntax,
        });
    }

    /// <summary>
    /// NativeAOT-safe overload that exports a JSON Schema from <see cref="JsonTypeInfo{T}"/>
    /// and binds it to a single statically typed CEL variable.
    /// </summary>
    public static CelEnv CreateForVariable<T>(
        string variableName,
        JsonTypeInfo<T> typeInfo,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        ArgumentNullException.ThrowIfNull(typeInfo);
        JsonNode schemaNode = JsonSchemaExporter.GetJsonSchemaAsNode(typeInfo);
        using JsonDocument doc = JsonDocument.Parse(schemaNode.ToJsonString());
        return CreateForVariable(variableName, doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }

    /// <summary>
    /// Exports a JSON Schema from <typeparamref name="T"/> and binds it to a single statically typed CEL variable.
    /// </summary>
    [RequiresUnreferencedCode("Uses reflection-based JsonSerializerOptions to export JSON Schema. Use the JsonTypeInfo<T> overload for NativeAOT.")]
    [RequiresDynamicCode("Uses reflection-based JsonSerializerOptions to export JSON Schema. Use the JsonTypeInfo<T> overload for NativeAOT.")]
    public static CelEnv CreateForVariable<T>(
        string variableName,
        JsonSerializerOptions? serializerOptions = null,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        IReadOnlyList<CelLibrary>? libraries = null,
        bool enableOptionalSyntax = false,
        ITypeProvider? fallbackTypeProvider = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        JsonSerializerOptions effectiveSerializerOptions = serializerOptions ?? GetDefaultExportOptions();
        JsonNode schemaNode = JsonSchemaExporter.GetJsonSchemaAsNode(effectiveSerializerOptions, typeof(T));
        using JsonDocument doc = JsonDocument.Parse(schemaNode.ToJsonString());
        return CreateForVariable(variableName, doc.RootElement, jsonOptions, schemaOptions, libraries, enableOptionalSyntax, fallbackTypeProvider);
    }
}
