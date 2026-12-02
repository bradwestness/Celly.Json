using System.Collections;
using System.Text.Json;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A lazy, zero-copy CEL <see cref="ListValue"/> backed directly by a <see cref="JsonElement"/>
/// of kind <see cref="JsonValueKind.Array"/>.
/// </summary>
public sealed class JsonElementListValue : ListValue, IContainsTester, ISizedValue, IIterableValue
{
    private readonly JsonElementReadOnlyList _backing;

    /// <summary>
    /// Creates a lazy CEL list wrapper over a <see cref="JsonElement"/> array.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when <paramref name="element"/> is not a JSON array.</exception>
    public JsonElementListValue(JsonElement element, CelJsonOptions? options = null)
        : this(CreateBackingList(element, options ?? CelJsonOptions.Default))
    {
    }

    private JsonElementListValue(JsonElementReadOnlyList backing)
        : base(backing)
    {
        _backing = backing;
    }

    private static JsonElementReadOnlyList CreateBackingList(JsonElement element, CelJsonOptions options)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException($"Expected JsonValueKind.Array, got {element.ValueKind}.", nameof(element));
        }

        return new JsonElementReadOnlyList(element, options);
    }

    /// <summary>
    /// Gets the underlying <see cref="JsonElement"/>.
    /// </summary>
    public JsonElement Element => _backing.Element;

    /// <summary>
    /// Returns a copy whose underlying <see cref="JsonElement"/> is cloned and independent of its <see cref="JsonDocument"/>.
    /// </summary>
    public JsonElementListValue Detach() => new(_backing.Element.Clone(), _backing.Options);

    /// <inheritdoc />
    CelValue ISizedValue.Size() => IntValue.Of(_backing.Count);

    /// <inheritdoc />
    CelValue IContainsTester.Contains(CelValue element)
    {
        // Zero-allocation scan over EnumerateArray() using ValueEquals / primitive checks
        CelJsonOptions options = _backing.Options;
        foreach (JsonElement item in _backing.Element.EnumerateArray())
        {
            if (JsonElementConverter.EqualsCelValue(in item, element, options))
            {
                return BoolValue.True;
            }
        }

        return BoolValue.False;
    }

    /// <inheritdoc />
    IEnumerable<CelValue> IIterableValue.Iterate() => _backing;

    /// <inheritdoc />
    public override bool EqualTo(CelValue other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is not ListValue otherList)
        {
            return false;
        }

        int count = _backing.Count;
        IReadOnlyList<CelValue> otherElements = otherList.Elements;
        if (count != otherElements.Count)
        {
            return false;
        }

        // Use EnumerateArray() for O(N) traversal instead of O(N^2) JsonElement[i] indexing
        CelJsonOptions options = _backing.Options;
        int idx = 0;
        foreach (JsonElement item in _backing.Element.EnumerateArray())
        {
            if (!JsonElementConverter.EqualsCelValue(in item, otherElements[idx], options))
            {
                return false;
            }

            idx++;
        }

        return true;
    }

    /// <inheritdoc />
    public override object ToNative() => _backing.Element;

    /// <inheritdoc />
    public override string ToString() => _backing.Element.GetRawText();

    private sealed class JsonElementReadOnlyList(JsonElement element, CelJsonOptions options) : IReadOnlyList<CelValue>
    {
        public readonly JsonElement Element = element;
        public readonly CelJsonOptions Options = options;

        public int Count => Element.GetArrayLength();

        public CelValue this[int index]
        {
            get
            {
                JsonElement item = Element[index];
                return JsonElementConverter.ToCelValue(in item, Options);
            }
        }

        public IEnumerator<CelValue> GetEnumerator() => new Enumerator(Element, Options);

        IEnumerator IEnumerable.GetEnumerator() => new Enumerator(Element, Options);

        private sealed class Enumerator(JsonElement array, CelJsonOptions options) : IEnumerator<CelValue>
        {
            private JsonElement.ArrayEnumerator _inner = array.EnumerateArray();
            private readonly CelJsonOptions _options = options;
            private CelValue _current = NullValue.Instance;

            public CelValue Current => _current;

            object IEnumerator.Current => _current;

            public bool MoveNext()
            {
                if (_inner.MoveNext())
                {
                    JsonElement item = _inner.Current;
                    _current = JsonElementConverter.ToCelValue(in item, _options);
                    return true;
                }

                return false;
            }

            public void Reset() => _inner.Reset();

            public void Dispose() => _inner.Dispose();
        }
    }
}
