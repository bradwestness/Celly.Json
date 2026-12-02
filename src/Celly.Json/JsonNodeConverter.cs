using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Fast, AOT-safe conversion helpers between <see cref="JsonNode"/> and <see cref="CelValue"/>.
/// </summary>
internal static class JsonNodeConverter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CelValue ToCelValue(JsonNode? node, CelJsonOptions options)
    {
        if (node is null)
        {
            return NullValue.Instance;
        }

        if (node is JsonObject obj)
        {
            return new JsonNodeObjectValue(obj, options);
        }

        if (node is JsonArray arr)
        {
            return new JsonNodeListValue(arr, options);
        }

        if (node is JsonValue val)
        {
            return ConvertJsonValue(val, options);
        }

        return NullValue.Instance;
    }

    private static CelValue ConvertJsonValue(JsonValue val, CelJsonOptions options)
    {
        // Fast path: JsonValue created from JsonElement (very common after JsonNode.Parse)
        if (val.TryGetValue(out JsonElement elem))
        {
            return JsonElementConverter.ToCelValue(in elem, options);
        }

        return val.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => NullValue.Instance,
            JsonValueKind.True => BoolValue.True,
            JsonValueKind.False => BoolValue.False,
            JsonValueKind.String => val.TryGetValue(out string? s) ? StringValue.Of(s) : StringValue.Of(val.ToString()),
            JsonValueKind.Number => ConvertJsonValueNumber(val, options.NumberHandling),
            _ => NullValue.Instance,
        };
    }

    private static CelValue ConvertJsonValueNumber(JsonValue val, CelJsonNumberHandling handling)
    {
        if (handling == CelJsonNumberHandling.AlwaysDouble)
        {
            return DoubleValue.Of(ExtractDouble(val));
        }

        if (val.TryGetValue(out long i64))
        {
            return IntValue.Of(i64);
        }

        if (val.TryGetValue(out int i32))
        {
            return IntValue.Of(i32);
        }

        if (val.TryGetValue(out short i16))
        {
            return IntValue.Of(i16);
        }

        if (val.TryGetValue(out sbyte i8))
        {
            return IntValue.Of(i8);
        }

        if (val.TryGetValue(out byte u8))
        {
            return IntValue.Of(u8);
        }

        if (val.TryGetValue(out ushort u16))
        {
            return IntValue.Of(u16);
        }

        if (val.TryGetValue(out uint u32))
        {
            return IntValue.Of(u32);
        }

        if (val.TryGetValue(out ulong u64))
        {
            if (u64 <= long.MaxValue)
            {
                return IntValue.Of(checked((long)u64));
            }

            return handling == CelJsonNumberHandling.PreferInt64ThenUInt64ThenDouble
                ? UintValue.Of(u64)
                : DoubleValue.Of(u64);
        }

        return DoubleValue.Of(ExtractDouble(val));
    }

    private static double ExtractDouble(JsonValue val)
    {
        if (val.TryGetValue(out double d))
        {
            return d;
        }

        if (val.TryGetValue(out float f))
        {
            return f;
        }

        if (val.TryGetValue(out decimal dec))
        {
            return (double)dec;
        }

        if (val.TryGetValue(out long i64))
        {
            return i64;
        }

        if (val.TryGetValue(out int i32))
        {
            return i32;
        }

        if (val.TryGetValue(out ulong u64))
        {
            return u64;
        }

        if (val.TryGetValue(out uint u32))
        {
            return u32;
        }

        if (val.TryGetValue(out short i16))
        {
            return i16;
        }

        if (val.TryGetValue(out ushort u16))
        {
            return u16;
        }

        if (val.TryGetValue(out byte u8))
        {
            return u8;
        }

        if (val.TryGetValue(out sbyte i8))
        {
            return i8;
        }

        return double.Parse(val.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetProperty(JsonObject obj, string name, StringComparison comparison, out JsonNode? value)
    {
        if (comparison == StringComparison.Ordinal)
        {
            return obj.TryGetPropertyValue(name, out value);
        }

        foreach (KeyValuePair<string, JsonNode?> kvp in obj)
        {
            if (string.Equals(kvp.Key, name, comparison))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null;
        return false;
    }
}
