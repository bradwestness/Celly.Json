using System.Runtime.CompilerServices;
using System.Text.Json;
using Celly.Stdlib;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Fast conversion helpers between <see cref="JsonElement"/> and <see cref="CelValue"/>.
/// </summary>
internal static class JsonElementConverter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CelValue ToCelValue(in JsonElement element, CelJsonOptions options)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => NullValue.Instance,
            JsonValueKind.True => BoolValue.True,
            JsonValueKind.False => BoolValue.False,
            JsonValueKind.Number => ConvertNumber(in element, options.NumberHandling),
            JsonValueKind.String => StringValue.Of(element.GetString() ?? string.Empty),
            JsonValueKind.Object => new JsonElementObjectValue(element, options),
            JsonValueKind.Array => new JsonElementListValue(element, options),
            _ => NullValue.Instance,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CelValue ToFieldCelValue(string fieldName, in JsonElement element, CelJsonOptions options)
    {
        if (options.FieldFormats is not null &&
            element.ValueKind == JsonValueKind.String &&
            options.FieldFormats.TryGetValue(fieldName, out JsonStringFormat format) &&
            format != JsonStringFormat.None)
        {
            return ConvertFormattedString(element.GetString() ?? string.Empty, format);
        }

        return ToCelValue(in element, options);
    }

    public static CelValue ConvertFormattedString(string value, JsonStringFormat format)
    {
        return format switch
        {
            JsonStringFormat.DateTime => TimeFunctions.ParseTimestamp(value),
            JsonStringFormat.Duration => TimeFunctions.ParseDuration(value),
            JsonStringFormat.Byte => ParseBase64(value),
            _ => StringValue.Of(value),
        };
    }

    private static CelValue ParseBase64(string value)
    {
        try
        {
            return BytesValue.Of(Convert.FromBase64String(value));
        }
        catch (FormatException ex)
        {
            return new ErrorValue($"Invalid base64 value: {ex.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CelValue ConvertNumber(in JsonElement element, CelJsonNumberHandling handling)
    {
        return handling switch
        {
            CelJsonNumberHandling.AlwaysDouble => DoubleValue.Of(element.GetDouble()),
            CelJsonNumberHandling.PreferInt64ThenUInt64ThenDouble =>
                element.TryGetInt64(out long signed) ? IntValue.Of(signed) :
                element.TryGetUInt64(out ulong unsigned) ? UintValue.Of(unsigned) :
                DoubleValue.Of(element.GetDouble()),
            _ => element.TryGetInt64(out long i64)
                ? IntValue.Of(i64)
                : DoubleValue.Of(element.GetDouble()),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetProperty(in JsonElement obj, string name, StringComparison comparison, out JsonElement value)
    {
        if (comparison == StringComparison.Ordinal)
        {
            return obj.TryGetProperty(name, out value);
        }

        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, comparison))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Compares a <see cref="JsonElement"/> against a <see cref="CelValue"/> without allocating
    /// intermediate <see cref="CelValue"/> or <see cref="string"/> wrappers for primitive JSON kinds.
    /// </summary>
    public static bool EqualsCelValue(in JsonElement element, CelValue target, CelJsonOptions options)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return target is NullValue;

            case JsonValueKind.True:
                return target is BoolValue { Value: true };

            case JsonValueKind.False:
                return target is BoolValue { Value: false };

            case JsonValueKind.String:
                return target is StringValue sv && element.ValueEquals(sv.Value);

            case JsonValueKind.Number:
                return EqualsNumber(in element, target, options.NumberHandling);

            case JsonValueKind.Object:
                return new JsonElementObjectValue(element, options).EqualTo(target);

            case JsonValueKind.Array:
                return new JsonElementListValue(element, options).EqualTo(target);

            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EqualsNumber(in JsonElement element, CelValue target, CelJsonNumberHandling handling)
    {
        if (handling == CelJsonNumberHandling.AlwaysDouble)
        {
            double d = element.GetDouble();
            return target switch
            {
                DoubleValue dv => !double.IsNaN(d) && !double.IsNaN(dv.Value) && d.Equals(dv.Value),
                IntValue iv => NumericCompare.Compare(d, iv.Value) == 0,
                UintValue uv => NumericCompare.Compare(d, uv.Value) == 0,
                _ => false,
            };
        }

        if (element.TryGetInt64(out long i64))
        {
            return target switch
            {
                IntValue iv => i64 == iv.Value,
                UintValue uv => NumericCompare.Compare(i64, uv.Value) == 0,
                DoubleValue dv => NumericCompare.Compare(i64, dv.Value) == 0,
                _ => false,
            };
        }

        if (handling == CelJsonNumberHandling.PreferInt64ThenUInt64ThenDouble && element.TryGetUInt64(out ulong u64))
        {
            return target switch
            {
                UintValue uv => u64 == uv.Value,
                IntValue iv => NumericCompare.Compare(u64, iv.Value) == 0,
                DoubleValue dv => NumericCompare.Compare(u64, dv.Value) == 0,
                _ => false,
            };
        }

        double dbl = element.GetDouble();
        return target switch
        {
            DoubleValue dv => !double.IsNaN(dbl) && !double.IsNaN(dv.Value) && dbl.Equals(dv.Value),
            IntValue iv => NumericCompare.Compare(dbl, iv.Value) == 0,
            UintValue uv => NumericCompare.Compare(dbl, uv.Value) == 0,
            _ => false,
        };
    }

    /// <summary>
    /// Ensures any returned <see cref="CelValue"/> that references a pooled <see cref="JsonDocument"/>
    /// is cloned so it remains valid after the <see cref="JsonDocument"/> is disposed.
    /// Scalar values (<see cref="BoolValue"/>, <see cref="IntValue"/>, <see cref="StringValue"/>, etc.)
    /// are returned immediately with zero overhead.
    /// </summary>
    public static CelValue Detach(CelValue value)
    {
        return value switch
        {
            JsonElementObjectValue obj => obj.Detach(),
            JsonElementListValue list => list.Detach(),
            OptionalValue { HasValue: true } opt => DetachOptional(opt),
            ListValue list when ContainsJsonElementBacked(list) => DetachList(list),
            MapValue map when ContainsJsonElementBacked(map) => DetachMap(map),
            _ => value,
        };
    }

    private static OptionalValue DetachOptional(OptionalValue opt)
    {
        CelValue detached = Detach(opt.Value);
        return ReferenceEquals(detached, opt.Value) ? opt : OptionalValue.OfValue(detached);
    }

    private static bool ContainsJsonElementBacked(ListValue list)
    {
        IReadOnlyList<CelValue> elements = list.Elements;
        for (int i = 0; i < elements.Count; i++)
        {
            CelValue el = elements[i];
            if (el is JsonElementObjectValue or JsonElementListValue or OptionalValue { HasValue: true } or ListValue or MapValue)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsJsonElementBacked(MapValue map)
    {
        IReadOnlyList<CelValue> keys = map.Keys;
        for (int i = 0; i < keys.Count; i++)
        {
            if (map.TryGet(keys[i], out CelValue? val) &&
                val is JsonElementObjectValue or JsonElementListValue or OptionalValue { HasValue: true } or ListValue or MapValue)
            {
                return true;
            }
        }

        return false;
    }

    private static ListValue DetachList(ListValue list)
    {
        IReadOnlyList<CelValue> elements = list.Elements;
        CelValue[]? copy = null;
        for (int i = 0; i < elements.Count; i++)
        {
            CelValue original = elements[i];
            CelValue detached = Detach(original);
            if (!ReferenceEquals(detached, original))
            {
                if (copy is null)
                {
                    copy = new CelValue[elements.Count];
                    for (int j = 0; j < i; j++)
                    {
                        copy[j] = elements[j];
                    }
                }
            }

            if (copy is not null)
            {
                copy[i] = detached;
            }
        }

        return copy is null ? list : ListValue.Of(copy);
    }

    private static CelValue DetachMap(MapValue map)
    {
        IReadOnlyList<CelValue> keys = map.Keys;
        bool changed = false;
        var pairs = new KeyValuePair<CelValue, CelValue>[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            CelValue key = keys[i];
            CelValue val = map.TryGet(key, out CelValue? found) && found is not null ? found : NullValue.Instance;
            CelValue detached = Detach(val);
            if (!ReferenceEquals(detached, val))
            {
                changed = true;
            }

            pairs[i] = new KeyValuePair<CelValue, CelValue>(key, detached);
        }

        return changed ? MapValue.Build(pairs) : map;
    }
}
