using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A lazy, zero-copy CEL <see cref="ListValue"/> backed directly by a <see cref="JsonArray"/>.
/// </summary>
public sealed class JsonNodeListValue : ListValue, IContainsTester, ISizedValue
{
    private readonly JsonArray _array;
    private readonly CelJsonOptions _options;

    /// <summary>
    /// Creates a lazy CEL list wrapper over a <see cref="JsonArray"/>.
    /// </summary>
    public JsonNodeListValue(JsonArray array, CelJsonOptions? options = null)
        : base(CreateBackingList(array, options ?? CelJsonOptions.Default))
    {
        _array = array;
        _options = options ?? CelJsonOptions.Default;
    }

    private static JsonArrayReadOnlyList CreateBackingList(JsonArray array, CelJsonOptions options)
    {
        ArgumentNullException.ThrowIfNull(array);
        return new JsonArrayReadOnlyList(array, options);
    }

    /// <summary>
    /// Gets the underlying <see cref="JsonArray"/>.
    /// </summary>
    public JsonArray Node => _array;

    /// <inheritdoc />
    CelValue ISizedValue.Size() => IntValue.Of(_array.Count);

    /// <inheritdoc />
    CelValue IContainsTester.Contains(CelValue element)
    {
        int count = _array.Count;
        for (int i = 0; i < count; i++)
        {
            JsonNode? item = _array[i];
            if (item is null)
            {
                if (element is NullValue)
                {
                    return BoolValue.True;
                }

                continue;
            }

            if (item is JsonValue jv && jv.TryGetValue(out JsonElement je))
            {
                if (JsonElementConverter.EqualsCelValue(in je, element, _options))
                {
                    return BoolValue.True;
                }

                continue;
            }

            if (JsonNodeConverter.ToCelValue(item, _options).EqualTo(element))
            {
                return BoolValue.True;
            }
        }

        return BoolValue.False;
    }

    /// <inheritdoc />
    public override object ToNative() => _array;

    /// <inheritdoc />
    public override string ToString() => _array.ToJsonString();

    private sealed class JsonArrayReadOnlyList(JsonArray array, CelJsonOptions options) : IReadOnlyList<CelValue>
    {
        private readonly JsonArray _array = array;
        private readonly CelJsonOptions _options = options;

        public int Count => _array.Count;

        public CelValue this[int index] => JsonNodeConverter.ToCelValue(_array[index], _options);

        public IEnumerator<CelValue> GetEnumerator()
        {
            for (int i = 0; i < _array.Count; i++)
            {
                yield return JsonNodeConverter.ToCelValue(_array[i], _options);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
