using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Celly.Json;

/// <summary>
/// Core <see cref="PipeReader"/> NDJSON streaming loops backing <see cref="CelJsonStreaming"/>.
/// </summary>
internal static class CelJsonPipeLineProcessor
{
    public static async IAsyncEnumerable<JsonElement> EnumeratePipeLinesAsync(
        PipeReader reader,
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var evaluator = new StreamRecordEvaluator(predicate, projection, options);
        ArrayBufferWriter<byte>? bufferWriter = projection is null ? null : new ArrayBufferWriter<byte>(256);
        using Utf8JsonWriter? jsonWriter = bufferWriter is null ? null : new Utf8JsonWriter(bufferWriter, options.WriterOptions);

        bool isFirstLine = true;
        while (true)
        {
            ReadResult readResult = await ReadPipeAsync(reader, cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = readResult.Buffer;
            SequencePosition consumed = buffer.Start;
            SequencePosition examined = buffer.Start;
            bool hasPendingRead = true;

            try
            {
                while (NdjsonPipeLineReader.TryReadLine(ref buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> line))
                {
                    consumed = buffer.Start;
                    examined = buffer.Start;

                    if (TryProcessLine(line, evaluator, bufferWriter, jsonWriter, options.DocumentOptions, out JsonElement matched))
                    {
                        yield return matched;
                    }
                }

                examined = buffer.End;

                if (readResult.IsCompleted)
                {
                    if (NdjsonPipeLineReader.TryExtractFinalLine(buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> finalLine))
                    {
                        consumed = buffer.End;
                        if (TryProcessLine(finalLine, evaluator, bufferWriter, jsonWriter, options.DocumentOptions, out JsonElement matched))
                        {
                            yield return matched;
                        }
                    }
                    else
                    {
                        consumed = buffer.End;
                    }

                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    yield break;
                }

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    cancellationToken.ThrowIfCancellationRequested();
                    yield break;
                }

                NdjsonPipeLineReader.ValidateBufferedLength(buffer.Length, options.MaxLineBytes);
                reader.AdvanceTo(consumed, examined);
                hasPendingRead = false;
            }
            finally
            {
                if (hasPendingRead)
                {
                    reader.AdvanceTo(consumed, examined);
                }
            }
        }
    }

    public static async ValueTask<long> WriteNdjsonFromPipeAsync(
        PipeWriter writer,
        PipeReader reader,
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options,
        CancellationToken cancellationToken)
    {
        var evaluator = new StreamRecordEvaluator(predicate, projection, options);
        using var jsonWriter = new Utf8JsonWriter(writer, options.WriterOptions);

        long count = 0;
        long unflushedBytes = 0;
        bool isFirstLine = true;

        while (true)
        {
            ReadResult readResult = await ReadPipeAsync(reader, cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = readResult.Buffer;
            SequencePosition consumed = buffer.Start;
            SequencePosition examined = buffer.Start;
            bool hasPendingRead = true;

            try
            {
                while (NdjsonPipeLineReader.TryReadLine(ref buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> line))
                {
                    consumed = buffer.Start;
                    examined = buffer.Start;

                    if (TryWriteLineAsNdjson(line, writer, jsonWriter, evaluator, options.DocumentOptions, out long written))
                    {
                        count++;
                        unflushedBytes += written;
                        if (options.FlushPerRecord || unflushedBytes >= options.FlushThresholdBytes)
                        {
                            FlushResult flush = await FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
                            unflushedBytes = 0;
                            if (flush.IsCompleted || flush.IsCanceled)
                            {
                                return count;
                            }
                        }
                    }
                }

                examined = buffer.End;

                if (readResult.IsCompleted)
                {
                    if (NdjsonPipeLineReader.TryExtractFinalLine(buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> finalLine) &&
                        TryWriteLineAsNdjson(finalLine, writer, jsonWriter, evaluator, options.DocumentOptions, out long written))
                    {
                        count++;
                        unflushedBytes += written;
                    }

                    consumed = buffer.End;
                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    break;
                }

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
                }

                NdjsonPipeLineReader.ValidateBufferedLength(buffer.Length, options.MaxLineBytes);
                reader.AdvanceTo(consumed, examined);
                hasPendingRead = false;
            }
            finally
            {
                if (hasPendingRead)
                {
                    reader.AdvanceTo(consumed, examined);
                }
            }
        }

        if (unflushedBytes > 0)
        {
            await FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    public static async ValueTask<long> WriteJsonArrayFromPipeAsync(
        PipeWriter writer,
        PipeReader reader,
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options,
        CancellationToken cancellationToken)
    {
        var evaluator = new StreamRecordEvaluator(predicate, projection, options);
        using var jsonWriter = new Utf8JsonWriter(writer, options.WriterOptions);

        jsonWriter.WriteStartArray();
        long count = 0;
        long lastFlushedBytes = 0;
        bool isFirstLine = true;

        while (true)
        {
            ReadResult readResult = await ReadPipeAsync(reader, cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = readResult.Buffer;
            SequencePosition consumed = buffer.Start;
            SequencePosition examined = buffer.Start;
            bool hasPendingRead = true;

            try
            {
                while (NdjsonPipeLineReader.TryReadLine(ref buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> line))
                {
                    consumed = buffer.Start;
                    examined = buffer.Start;

                    if (TryWriteLineAsArrayItem(line, jsonWriter, evaluator, options.DocumentOptions))
                    {
                        count++;
                        long totalWritten = jsonWriter.BytesCommitted + jsonWriter.BytesPending;
                        if (options.FlushPerRecord || (totalWritten - lastFlushedBytes) >= options.FlushThresholdBytes)
                        {
                            jsonWriter.Flush();
                            lastFlushedBytes = jsonWriter.BytesCommitted;
                            FlushResult flush = await FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
                            if (flush.IsCompleted || flush.IsCanceled)
                            {
                                return count;
                            }
                        }
                    }
                }

                examined = buffer.End;

                if (readResult.IsCompleted)
                {
                    if (NdjsonPipeLineReader.TryExtractFinalLine(buffer, options.MaxLineBytes, ref isFirstLine, out ReadOnlySequence<byte> finalLine) &&
                        TryWriteLineAsArrayItem(finalLine, jsonWriter, evaluator, options.DocumentOptions))
                    {
                        count++;
                    }

                    consumed = buffer.End;
                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    break;
                }

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(consumed, examined);
                    hasPendingRead = false;
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
                }

                NdjsonPipeLineReader.ValidateBufferedLength(buffer.Length, options.MaxLineBytes);
                reader.AdvanceTo(consumed, examined);
                hasPendingRead = false;
            }
            finally
            {
                if (hasPendingRead)
                {
                    reader.AdvanceTo(consumed, examined);
                }
            }
        }

        jsonWriter.WriteEndArray();
        jsonWriter.Flush();
        await FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
        return count;
    }

    internal static async ValueTask<ReadResult> ReadPipeAsync(PipeReader reader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    internal static async ValueTask<FlushResult> FlushPipeAsync(PipeWriter writer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
    }

    internal static long WriteNdjsonRecord(
        PipeWriter writer,
        Utf8JsonWriter jsonWriter,
        StreamRecordEvaluator evaluator,
        JsonElement element)
    {
        jsonWriter.Reset(writer);
        evaluator.WriteRecord(jsonWriter, element);
        jsonWriter.Flush();
        long recordBytes = jsonWriter.BytesCommitted;

        Span<byte> newline = writer.GetSpan(1);
        newline[0] = (byte)'\n';
        writer.Advance(1);
        return recordBytes + 1;
    }

    private static bool TryProcessLine(
        ReadOnlySequence<byte> line,
        StreamRecordEvaluator evaluator,
        ArrayBufferWriter<byte>? bufferWriter,
        Utf8JsonWriter? jsonWriter,
        JsonDocumentOptions documentOptions,
        out JsonElement result)
    {
        if (NdjsonPipeLineReader.IsAsciiWhitespaceOnly(line))
        {
            result = default;
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(line, documentOptions);
        JsonElement root = doc.RootElement;
        if (!evaluator.Matches(root))
        {
            result = default;
            return false;
        }

        result = bufferWriter is not null && jsonWriter is not null
            ? evaluator.ProjectDetached(root, bufferWriter, jsonWriter, documentOptions)
            : root.Clone();
        return true;
    }

    private static bool TryWriteLineAsNdjson(
        ReadOnlySequence<byte> line,
        PipeWriter writer,
        Utf8JsonWriter jsonWriter,
        StreamRecordEvaluator evaluator,
        JsonDocumentOptions documentOptions,
        out long bytesWritten)
    {
        if (NdjsonPipeLineReader.IsAsciiWhitespaceOnly(line))
        {
            bytesWritten = 0;
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(line, documentOptions);
        JsonElement root = doc.RootElement;
        if (!evaluator.Matches(root))
        {
            bytesWritten = 0;
            return false;
        }

        bytesWritten = WriteNdjsonRecord(writer, jsonWriter, evaluator, root);
        return true;
    }

    private static bool TryWriteLineAsArrayItem(
        ReadOnlySequence<byte> line,
        Utf8JsonWriter jsonWriter,
        StreamRecordEvaluator evaluator,
        JsonDocumentOptions documentOptions)
    {
        if (NdjsonPipeLineReader.IsAsciiWhitespaceOnly(line))
        {
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(line, documentOptions);
        JsonElement root = doc.RootElement;
        if (!evaluator.Matches(root))
        {
            return false;
        }

        evaluator.WriteRecord(jsonWriter, root);
        return true;
    }
}
