using System.Text.Json;
using Celly.Checking;
using Celly.Types;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A Celly extension library providing <c>json.parse(string)</c> and <c>json.stringify(dyn)</c>
/// directly inside CEL expressions.
/// </summary>
public static class JsonLibrary
{
    /// <summary>
    /// Default shared <see cref="CelLibrary"/> instance using <see cref="CelJsonOptions.Default"/>.
    /// Pass to <see cref="CelEnvSettings.Libraries"/> to enable <c>json.parse</c> and <c>json.stringify</c>.
    /// </summary>
    public static CelLibrary Instance { get; } = Create();

    /// <summary>
    /// Creates a <see cref="CelLibrary"/> configured with custom <see cref="CelJsonOptions"/>
    /// and optional <see cref="JsonDocumentOptions"/> / <see cref="JsonWriterOptions"/>.
    /// </summary>
    public static CelLibrary Create(
        CelJsonOptions? options = null,
        JsonDocumentOptions documentOptions = default,
        JsonWriterOptions writerOptions = default)
    {
        CelJsonOptions jsonOptions = options ?? CelJsonOptions.Default;

        return new CelLibrary
        {
            Name = "json",
            FunctionDecls =
            [
                new FunctionDecl(
                    "json.parse",
                    [new OverloadDecl("json_parse_string", [CelType.String], CelType.Dyn, isInstance: false)]),
                new FunctionDecl(
                    "json.stringify",
                    [new OverloadDecl("json_stringify_dyn", [CelType.Dyn], CelType.String, isInstance: false)]),
            ],
            Functions = registry =>
            {
                registry.Register("json.parse", args =>
                {
                    if (args.Length != 1 || args[0] is not StringValue sv)
                    {
                        return ErrorValue.NoSuchOverload();
                    }

                    try
                    {
                        using JsonDocument doc = JsonDocument.Parse(sv.Value, documentOptions);
                        JsonElement detached = doc.RootElement.Clone();
                        return JsonElementConverter.ToCelValue(in detached, jsonOptions);
                    }
                    catch (JsonException ex)
                    {
                        return new ErrorValue($"json.parse failed: {ex.Message}");
                    }
                });

                registry.Register("json.stringify", args =>
                {
                    if (args.Length != 1)
                    {
                        return ErrorValue.NoSuchOverload();
                    }

                    try
                    {
                        return StringValue.Of(args[0].ToJsonString(writerOptions));
                    }
                    catch (InvalidOperationException ex)
                    {
                        return new ErrorValue(ex.Message);
                    }
                });
            },
        };
    }
}
