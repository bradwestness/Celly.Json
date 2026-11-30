using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Stdlib;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// High-performance, minimal-allocation serializer for writing <see cref="CelValue"/> results
/// to <see cref="Utf8JsonWriter"/>, JSON strings, or <see cref="JsonNode"/> trees.
/// </summary>
public static class CelJsonWriter
{
    private const int MaxPooledBufferCapacity = 64 * 1024;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;

    private static ArrayBufferWriter<byte> RentBuffer()
    {
        ArrayBufferWriter<byte>? buf = t_buffer;
        if (buf is null)
        {
            return new ArrayBufferWriter<byte>(256);
        }

        t_buffer = null;
        buf.ResetWrittenCount();
        return buf;
    }

    private static void ReturnBuffer(ArrayBufferWriter<byte> buffer)
    {
        if (buffer.Capacity <= MaxPooledBufferCapacity)
        {
            buffer.ResetWrittenCount();
            t_buffer = buffer;
        }
    }

    /// <summary>
    /// Writes a <see cref="CelValue"/> directly to a <see cref="Utf8JsonWriter"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="value"/> is an <see cref="ErrorValue"/>, <see cref="UnknownValue"/>,
    /// or another unsupported CEL value type.
    /// </exception>
    public static void Write(Utf8JsonWriter writer, CelValue value)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        switch (value)
        {
            case NullValue:
                writer.WriteNullValue();
                break;

            case BoolValue b:
                writer.WriteBooleanValue(b.Value);
                break;

            case IntValue i:
                writer.WriteNumberValue(i.Value);
                break;

            case UintValue u:
                writer.WriteNumberValue(u.Value);
                break;

            case DoubleValue d:
                WriteDouble(writer, d.Value);
                break;

            case StringValue s:
                writer.WriteStringValue(s.Value);
                break;

            case BytesValue bytes:
                writer.WriteBase64StringValue(bytes.Span);
                break;

            case TimestampValue ts:
                writer.WriteStringValue(Rfc3339.Format(ts.Data));
                break;

            case DurationValue dur:
                WriteDuration(writer, dur.Data);
                break;

            case EnumValue e:
                writer.WriteNumberValue(e.Number);
                break;

            default:
                WriteCompositeOrSpecial(writer, value);
                break;
        }
    }

    private static void WriteCompositeOrSpecial(Utf8JsonWriter writer, CelValue value)
    {
        switch (value)
        {
            case OptionalValue opt:
                if (opt.HasValue)
                {
                    Write(writer, opt.Value);
                }
                else
                {
                    writer.WriteNullValue();
                }

                break;

            case JsonElementObjectValue jsonObj:
                jsonObj.Element.WriteTo(writer);
                break;

            case JsonElementListValue jsonList:
                jsonList.Element.WriteTo(writer);
                break;

            case JsonNodeObjectValue nodeObj:
                nodeObj.Node.WriteTo(writer);
                break;

            case JsonNodeListValue nodeList:
                nodeList.Node.WriteTo(writer);
                break;

            case ListValue list:
                WriteList(writer, list);
                break;

            case MapValue map:
                WriteMap(writer, map);
                break;

            case ErrorValue err:
                throw new InvalidOperationException($"Cannot serialize CEL error to JSON: {err.Message}");

            case UnknownValue:
                throw new InvalidOperationException("Cannot serialize CEL unknown value to JSON.");

            default:
                throw new InvalidOperationException($"Cannot serialize CEL value of type '{value.Type.Name}' to JSON.");
        }
    }

    private static void WriteList(Utf8JsonWriter writer, ListValue list)
    {
        writer.WriteStartArray();
        IReadOnlyList<CelValue> elements = list.Elements;
        for (int idx = 0; idx < elements.Count; idx++)
        {
            Write(writer, elements[idx]);
        }

        writer.WriteEndArray();
    }

    private static void WriteMap(Utf8JsonWriter writer, MapValue map)
    {
        writer.WriteStartObject();
        IReadOnlyList<CelValue> keys = map.Keys;
        for (int idx = 0; idx < keys.Count; idx++)
        {
            CelValue key = keys[idx];
            WritePropertyName(writer, key);
            if (map.TryGet(key, out CelValue? entryValue))
            {
                Write(writer, entryValue);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Serializes a <see cref="CelValue"/> to a JSON string.
    /// </summary>
    public static string ToJsonString(this CelValue value, JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(value);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                Write(writer, value);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    /// <summary>
    /// Serializes a <see cref="CelValue"/> to UTF-8 JSON bytes.
    /// </summary>
    public static byte[] ToUtf8JsonBytes(this CelValue value, JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(value);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                Write(writer, value);
            }

            return buffer.WrittenSpan.ToArray();
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    /// <summary>
    /// Converts a <see cref="CelValue"/> into a <see cref="JsonNode"/> DOM representation.
    /// </summary>
    public static JsonNode? ToJsonNode(this CelValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value switch
        {
            NullValue => null,
            BoolValue b => JsonValue.Create(b.Value),
            IntValue i => JsonValue.Create(i.Value),
            UintValue u => JsonValue.Create(u.Value),
            DoubleValue d => double.IsNaN(d.Value) ? JsonValue.Create("NaN")
                : double.IsPositiveInfinity(d.Value) ? JsonValue.Create("Infinity")
                : double.IsNegativeInfinity(d.Value) ? JsonValue.Create("-Infinity")
                : JsonValue.Create(d.Value),
            StringValue s => JsonValue.Create(s.Value),
            BytesValue bytes => JsonValue.Create(Convert.ToBase64String(bytes.Span)),
            TimestampValue ts => JsonValue.Create(Rfc3339.Format(ts.Data)),
            DurationValue dur => JsonValue.Create(FormatDuration(dur.Data)),
            EnumValue e => JsonValue.Create(e.Number),
            OptionalValue opt => opt.HasValue ? opt.Value.ToJsonNode() : null,
            JsonElementObjectValue jsonObj => JsonNode.Parse(jsonObj.Element.GetRawText()),
            JsonElementListValue jsonList => JsonNode.Parse(jsonList.Element.GetRawText()),
            JsonNodeObjectValue nodeObj => nodeObj.Node.DeepClone(),
            JsonNodeListValue nodeList => nodeList.Node.DeepClone(),
            ListValue list => ConvertListToJsonArray(list),
            MapValue map => ConvertMapToJsonObject(map),
            ErrorValue err => throw new InvalidOperationException($"Cannot convert CEL error to JsonNode: {err.Message}"),
            UnknownValue => throw new InvalidOperationException("Cannot convert CEL unknown value to JsonNode."),
            _ => throw new InvalidOperationException($"Cannot convert CEL value of type '{value.Type.Name}' to JsonNode."),
        };
    }

    private static JsonArray ConvertListToJsonArray(ListValue list)
    {
        var arr = new JsonArray();
        IReadOnlyList<CelValue> elements = list.Elements;
        for (int i = 0; i < elements.Count; i++)
        {
            arr.Add(elements[i].ToJsonNode());
        }

        return arr;
    }

    private static JsonObject ConvertMapToJsonObject(MapValue map)
    {
        var obj = new JsonObject();
        IReadOnlyList<CelValue> keys = map.Keys;
        for (int i = 0; i < keys.Count; i++)
        {
            CelValue key = keys[i];
            string keyStr = FormatMapKey(key);
            map.TryGet(key, out CelValue? entryValue);
            obj[keyStr] = entryValue?.ToJsonNode();
        }

        return obj;
    }

    private static void WriteDouble(Utf8JsonWriter writer, double value)
    {
        if (double.IsNaN(value))
        {
            writer.WriteStringValue("NaN");
        }
        else if (double.IsPositiveInfinity(value))
        {
            writer.WriteStringValue("Infinity");
        }
        else if (double.IsNegativeInfinity(value))
        {
            writer.WriteStringValue("-Infinity");
        }
        else
        {
            writer.WriteNumberValue(value);
        }
    }

    private static void WritePropertyName(Utf8JsonWriter writer, CelValue key)
    {
        switch (key)
        {
            case StringValue s:
                writer.WritePropertyName(s.Value);
                break;
            case IntValue i:
                Span<char> intBuf = stackalloc char[24];
                i.Value.TryFormat(intBuf, out int intWritten, provider: CultureInfo.InvariantCulture);
                writer.WritePropertyName(intBuf[..intWritten]);
                break;
            case UintValue u:
                Span<char> uintBuf = stackalloc char[24];
                u.Value.TryFormat(uintBuf, out int uintWritten, provider: CultureInfo.InvariantCulture);
                writer.WritePropertyName(uintBuf[..uintWritten]);
                break;
            case BoolValue b:
                writer.WritePropertyName(b.Value ? "true" : "false");
                break;
            default:
                writer.WritePropertyName(FormatMapKey(key));
                break;
        }
    }

    private static string FormatMapKey(CelValue key) => key switch
    {
        StringValue s => s.Value,
        IntValue i => i.Value.ToString(CultureInfo.InvariantCulture),
        UintValue u => u.Value.ToString(CultureInfo.InvariantCulture),
        BoolValue b => b.Value ? "true" : "false",
        _ => key.ToString() ?? string.Empty,
    };

    private static void WriteDuration(Utf8JsonWriter writer, CelDurationData dur)
    {
        Span<char> buf = stackalloc char[40];
        int written = FormatDurationToSpan(dur, buf);
        writer.WriteStringValue(buf[..written]);
    }

    private static string FormatDuration(CelDurationData dur)
    {
        Span<char> buf = stackalloc char[40];
        int written = FormatDurationToSpan(dur, buf);
        return new string(buf[..written]);
    }

    private static int FormatDurationToSpan(CelDurationData dur, Span<char> destination)
    {
        int pos = 0;
        long seconds = dur.Seconds;
        int nanos = dur.Nanos;

        if (seconds < 0 || nanos < 0)
        {
            destination[pos++] = '-';
            seconds = -seconds;
            nanos = -nanos;
        }

        seconds.TryFormat(destination[pos..], out int secWritten, provider: CultureInfo.InvariantCulture);
        pos += secWritten;

        if (nanos != 0)
        {
            destination[pos++] = '.';
            Span<char> frac = stackalloc char[9];
            nanos.TryFormat(frac, out _, "D9", CultureInfo.InvariantCulture);

            int fracLen = 9;
            while (fracLen > 0 && frac[fracLen - 1] == '0')
            {
                fracLen--;
            }

            frac[..fracLen].CopyTo(destination[pos..]);
            pos += fracLen;
        }

        destination[pos++] = 's';
        return pos;
    }
}
