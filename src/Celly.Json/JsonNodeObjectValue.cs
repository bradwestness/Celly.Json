using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Providers;
using Celly.Types;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A lazy, zero-materialization CEL map value backed directly by a <see cref="JsonObject"/>.
/// </summary>
public sealed class JsonNodeObjectValue : CelValue, IStructValue, ISizedValue, IIndexerValue, IContainsTester, IIterableValue
{
    private readonly JsonObject _node;
    private readonly CelJsonOptions _options;

    /// <summary>
    /// Creates a lazy CEL map wrapper over a <see cref="JsonObject"/>.
    /// </summary>
    public JsonNodeObjectValue(JsonObject node, CelJsonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        _node = node;
        _options = options ?? CelJsonOptions.Default;
    }

    /// <summary>
    /// Gets the underlying <see cref="JsonObject"/>.
    /// </summary>
    public JsonObject Node => _node;

    /// <inheritdoc />
    public override CelType Type => CelType.MapDyn;

    /// <inheritdoc />
    public CelValue GetField(string name)
    {
        if (!JsonNodeConverter.TryGetProperty(_node, name, _options.PropertyNameComparison, out JsonNode? prop))
        {
            return ErrorValue.NoSuchKey(StringValue.Of(name));
        }

        if (_options.FieldFormats is not null &&
            prop is JsonValue jv &&
            jv.GetValueKind() == JsonValueKind.String &&
            _options.FieldFormats.TryGetValue(name, out JsonStringFormat format) &&
            format != JsonStringFormat.None)
        {
            string str = jv.TryGetValue(out string? s) ? s : jv.ToString();
            return JsonElementConverter.ConvertFormattedString(str, format);
        }

        return JsonNodeConverter.ToCelValue(prop, _options);
    }

    /// <inheritdoc />
    public CelValue HasField(string name)
    {
        return BoolValue.Of(JsonNodeConverter.TryGetProperty(_node, name, _options.PropertyNameComparison, out _));
    }

    /// <inheritdoc />
    public CelValue Get(CelValue index)
    {
        if (index is StringValue s)
        {
            return GetField(s.Value);
        }

        return ErrorValue.NoSuchKey(index);
    }

    /// <inheritdoc />
    public CelValue Contains(CelValue element)
    {
        if (element is StringValue s)
        {
            return HasField(s.Value);
        }

        return BoolValue.False;
    }

    /// <inheritdoc />
    public CelValue Size() => IntValue.Of(_node.Count);

    /// <inheritdoc />
    public IEnumerable<CelValue> Iterate()
    {
        foreach (KeyValuePair<string, JsonNode?> kvp in _node)
        {
            yield return StringValue.Of(kvp.Key);
        }
    }

    /// <inheritdoc />
    public override bool EqualTo(CelValue other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is JsonNodeObjectValue otherNode)
        {
            if (_node.Count != otherNode._node.Count)
            {
                return false;
            }

            foreach (KeyValuePair<string, JsonNode?> kvp in _node)
            {
                if (!JsonNodeConverter.TryGetProperty(otherNode._node, kvp.Key, otherNode._options.PropertyNameComparison, out JsonNode? otherVal))
                {
                    return false;
                }

                CelValue left = JsonNodeConverter.ToCelValue(kvp.Value, _options);
                CelValue right = JsonNodeConverter.ToCelValue(otherVal, otherNode._options);
                if (!left.EqualTo(right))
                {
                    return false;
                }
            }

            return true;
        }

        if (other is MapValue otherMap)
        {
            if (_node.Count != otherMap.Count)
            {
                return false;
            }

            foreach (KeyValuePair<string, JsonNode?> kvp in _node)
            {
                if (!otherMap.TryGet(StringValue.Of(kvp.Key), out CelValue? otherVal))
                {
                    return false;
                }

                CelValue left = JsonNodeConverter.ToCelValue(kvp.Value, _options);
                if (!left.EqualTo(otherVal))
                {
                    return false;
                }
            }

            return true;
        }

        if (other is JsonElementObjectValue otherElem)
        {
            int count = 0;
            foreach (var prop in otherElem.Element.EnumerateObject())
            {
                count++;
                if (count > _node.Count)
                {
                    return false;
                }

                if (!JsonNodeConverter.TryGetProperty(_node, prop.Name, _options.PropertyNameComparison, out JsonNode? myVal))
                {
                    return false;
                }

                JsonElement propVal = prop.Value;
                CelValue left = JsonNodeConverter.ToCelValue(myVal, _options);
                CelValue right = JsonElementConverter.ToCelValue(in propVal, _options);
                if (!left.EqualTo(right))
                {
                    return false;
                }
            }

            return count == _node.Count;
        }

        return false;
    }

    /// <inheritdoc />
    public override object ToNative() => _node;

    /// <inheritdoc />
    public override string ToString() => _node.ToJsonString();
}
