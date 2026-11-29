using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Providers;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// An <see cref="ITypeAdapter"/> that lazily adapts <see cref="JsonElement"/>, <see cref="JsonDocument"/>,
/// and <see cref="JsonNode"/> values into Celly without eager dictionary/list materialization,
/// delegating all other .NET types to an inner adapter (by default <see cref="NativeTypeAdapter.Instance"/>).
/// </summary>
public sealed class JsonTypeAdapter : ITypeAdapter
{
    private readonly CelJsonOptions _options;
    private readonly ITypeAdapter _inner;

    /// <summary>
    /// Default shared instance using <see cref="CelJsonOptions.Default"/> and <see cref="NativeTypeAdapter.Instance"/>.
    /// </summary>
    public static JsonTypeAdapter Default { get; } = new();

    /// <summary>
    /// Creates a new <see cref="JsonTypeAdapter"/>.
    /// </summary>
    public JsonTypeAdapter(CelJsonOptions? options = null, ITypeAdapter? inner = null)
    {
        _options = options ?? CelJsonOptions.Default;
        _inner = inner ?? NativeTypeAdapter.Instance;
    }

    /// <inheritdoc />
    public CelValue NativeToValue(object? value)
    {
        return value switch
        {
            null => NullValue.Instance,
            CelValue cel => cel,
            JsonElement element => JsonElementConverter.ToCelValue(in element, _options),
            JsonDocument document => JsonElementConverter.ToCelValue(document.RootElement, _options),
            JsonNode node => JsonNodeConverter.ToCelValue(node, _options),
            _ => _inner.NativeToValue(value),
        };
    }
}
