using System.Text.Json;
using Celly.Providers;
using Celly.Types;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A lazy, zero-materialization CEL map value backed directly by a <see cref="JsonElement"/>
/// of kind <see cref="JsonValueKind.Object"/>.
/// </summary>
public sealed class JsonElementObjectValue : CelValue, IStructValue, ISizedValue, IIndexerValue, IContainsTester, IIterableValue
{
    private readonly JsonElement _element;
    private readonly CelJsonOptions _options;

    /// <summary>
    /// Creates a lazy CEL map wrapper over a <see cref="JsonElement"/> object.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when <paramref name="element"/> is not a JSON object.</exception>
    public JsonElementObjectValue(JsonElement element, CelJsonOptions? options = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Expected JsonValueKind.Object, got {element.ValueKind}.", nameof(element));
        }

        _element = element;
        _options = options ?? CelJsonOptions.Default;
    }

    /// <summary>
    /// Gets the underlying <see cref="JsonElement"/>.
    /// </summary>
    public JsonElement Element => _element;

    /// <inheritdoc />
    public override CelType Type => CelType.MapDyn;

    /// <summary>
    /// Returns a copy whose underlying <see cref="JsonElement"/> is cloned and independent of its <see cref="JsonDocument"/>.
    /// </summary>
    public JsonElementObjectValue Detach() => new(_element.Clone(), _options);

    /// <inheritdoc />
    public CelValue GetField(string name)
    {
        return JsonElementConverter.TryGetProperty(in _element, name, _options.PropertyNameComparison, out JsonElement prop)
            ? JsonElementConverter.ToFieldCelValue(name, in prop, _options)
            : ErrorValue.NoSuchKey(StringValue.Of(name));
    }

    /// <inheritdoc />
    public CelValue HasField(string name)
    {
        return BoolValue.Of(JsonElementConverter.TryGetProperty(in _element, name, _options.PropertyNameComparison, out _));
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
    public CelValue Size()
    {
        long count = 0;
        foreach (JsonProperty _ in _element.EnumerateObject())
        {
            count++;
        }

        return IntValue.Of(count);
    }

    /// <inheritdoc />
    public IEnumerable<CelValue> Iterate()
    {
        foreach (JsonProperty prop in _element.EnumerateObject())
        {
            yield return StringValue.Of(prop.Name);
        }
    }

    /// <inheritdoc />
    public override bool EqualTo(CelValue other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is JsonElementObjectValue otherJson)
        {
            return EqualToJsonObject(otherJson);
        }

        if (other is MapValue otherMap)
        {
            return EqualToMapValue(otherMap);
        }

        if (other is JsonNodeObjectValue otherNode)
        {
            return otherNode.EqualTo(this);
        }

        return false;
    }

    private bool EqualToJsonObject(JsonElementObjectValue other)
    {
        int count = 0;
        foreach (JsonProperty prop in _element.EnumerateObject())
        {
            count++;
            if (!JsonElementConverter.TryGetProperty(in other._element, prop.Name, other._options.PropertyNameComparison, out JsonElement otherProp))
            {
                return false;
            }

            JsonElement propVal = prop.Value;
            CelValue left = JsonElementConverter.ToCelValue(in propVal, _options);
            CelValue right = JsonElementConverter.ToCelValue(in otherProp, other._options);
            if (!left.EqualTo(right))
            {
                return false;
            }
        }

        int otherCount = 0;
        foreach (JsonProperty _ in other._element.EnumerateObject())
        {
            otherCount++;
        }

        return count == otherCount;
    }

    private bool EqualToMapValue(MapValue other)
    {
        int count = 0;
        foreach (JsonProperty prop in _element.EnumerateObject())
        {
            count++;
            if (count > other.Count)
            {
                return false;
            }

            if (!other.TryGet(StringValue.Of(prop.Name), out CelValue? otherVal))
            {
                return false;
            }

            JsonElement propVal = prop.Value;
            if (!JsonElementConverter.EqualsCelValue(in propVal, otherVal, _options))
            {
                return false;
            }
        }

        return count == other.Count;
    }

    /// <inheritdoc />
    public override object ToNative() => _element;

    /// <inheritdoc />
    public override string ToString() => _element.GetRawText();
}
