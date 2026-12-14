using System.Buffers;

namespace Celly.Json;

/// <summary>
/// Zero-string-allocation newline-delimited JSON (NDJSON) line framing helpers over
/// <see cref="ReadOnlySequence{T}"/> buffers produced by <see cref="System.IO.Pipelines.PipeReader"/>.
/// </summary>
internal static class NdjsonPipeLineReader
{
    public static bool TryReadLine(
        ref ReadOnlySequence<byte> buffer,
        int maxLineBytes,
        ref bool isFirstLine,
        out ReadOnlySequence<byte> line)
    {
        SequencePosition? newlinePos = buffer.PositionOf((byte)'\n');
        if (newlinePos is null)
        {
            line = default;
            return false;
        }

        ReadOnlySequence<byte> rawLine = buffer.Slice(0, newlinePos.Value);
        ValidateLineLength(rawLine.Length, maxLineBytes);

        buffer = buffer.Slice(buffer.GetPosition(1, newlinePos.Value));
        line = NormalizeLine(rawLine, ref isFirstLine);
        return true;
    }

    public static bool TryExtractFinalLine(
        ReadOnlySequence<byte> buffer,
        int maxLineBytes,
        ref bool isFirstLine,
        out ReadOnlySequence<byte> line)
    {
        if (buffer.IsEmpty)
        {
            line = default;
            return false;
        }

        ValidateLineLength(buffer.Length, maxLineBytes);
        line = NormalizeLine(buffer, ref isFirstLine);
        return !IsAsciiWhitespaceOnly(line);
    }

    public static void ValidateBufferedLength(long bufferedLength, int maxLineBytes)
    {
        ValidateLineLength(bufferedLength, maxLineBytes);
    }

    public static bool IsAsciiWhitespaceOnly(ReadOnlySequence<byte> sequence)
    {
        if (sequence.IsEmpty)
        {
            return true;
        }

        if (sequence.IsSingleSegment)
        {
            return IsAsciiWhitespaceOnly(sequence.FirstSpan);
        }

        foreach (ReadOnlyMemory<byte> segment in sequence)
        {
            if (!IsAsciiWhitespaceOnly(segment.Span))
            {
                return false;
            }
        }

        return true;
    }

    private static ReadOnlySequence<byte> NormalizeLine(ReadOnlySequence<byte> rawLine, ref bool isFirstLine)
    {
        if (isFirstLine)
        {
            isFirstLine = false;
            if (HasUtf8Bom(rawLine))
            {
                return rawLine.Slice(3);
            }
        }

        return rawLine;
    }

    private static bool HasUtf8Bom(ReadOnlySequence<byte> sequence)
    {
        if (sequence.Length < 3)
        {
            return false;
        }

        ReadOnlySpan<byte> first = sequence.FirstSpan;
        if (first.Length >= 3)
        {
            return first[0] == 0xEF && first[1] == 0xBB && first[2] == 0xBF;
        }

        Span<byte> prefix = stackalloc byte[3];
        sequence.Slice(0, 3).CopyTo(prefix);
        return prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF;
    }

    private static bool IsAsciiWhitespaceOnly(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            byte b = span[i];
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateLineLength(long length, int maxLineBytes)
    {
        if (length > maxLineBytes)
        {
            throw new InvalidDataException($"NDJSON line length ({length} bytes) exceeds maximum allowed length of {maxLineBytes} bytes.");
        }
    }
}
