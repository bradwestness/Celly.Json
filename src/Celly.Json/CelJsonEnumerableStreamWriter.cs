using System.IO.Pipelines;
using System.Text.Json;

namespace Celly.Json;

/// <summary>
/// Core <see cref="IAsyncEnumerable{T}"/> to <see cref="PipeWriter"/> NDJSON and JSON-array
/// streaming writers backing <see cref="CelJsonStreaming"/>.
/// </summary>
internal static class CelJsonEnumerableStreamWriter
{
    public static async ValueTask<long> WriteNdjsonFromEnumerableAsync(
        PipeWriter writer,
        IAsyncEnumerable<JsonElement> source,
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options,
        CancellationToken cancellationToken)
    {
        var evaluator = new StreamRecordEvaluator(predicate, projection, options);
        using var jsonWriter = new Utf8JsonWriter(writer, options.WriterOptions);

        long count = 0;
        long unflushedBytes = 0;

        await foreach (JsonElement element in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!evaluator.Matches(element))
            {
                continue;
            }

            unflushedBytes += CelJsonPipeLineProcessor.WriteNdjsonRecord(writer, jsonWriter, evaluator, element);
            count++;

            if (options.FlushPerRecord || unflushedBytes >= options.FlushThresholdBytes)
            {
                FlushResult flush = await CelJsonPipeLineProcessor.FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
                unflushedBytes = 0;
                if (flush.IsCompleted || flush.IsCanceled)
                {
                    return count;
                }
            }
        }

        if (unflushedBytes > 0)
        {
            await CelJsonPipeLineProcessor.FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    public static async ValueTask<long> WriteJsonArrayFromEnumerableAsync(
        PipeWriter writer,
        IAsyncEnumerable<JsonElement> source,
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

        await foreach (JsonElement element in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!evaluator.Matches(element))
            {
                continue;
            }

            evaluator.WriteRecord(jsonWriter, element);
            count++;

            long totalWritten = jsonWriter.BytesCommitted + jsonWriter.BytesPending;
            if (options.FlushPerRecord || (totalWritten - lastFlushedBytes) >= options.FlushThresholdBytes)
            {
                jsonWriter.Flush();
                lastFlushedBytes = jsonWriter.BytesCommitted;
                FlushResult flush = await CelJsonPipeLineProcessor.FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
                if (flush.IsCompleted || flush.IsCanceled)
                {
                    return count;
                }
            }
        }

        jsonWriter.WriteEndArray();
        jsonWriter.Flush();
        await CelJsonPipeLineProcessor.FlushPipeAsync(writer, cancellationToken).ConfigureAwait(false);
        return count;
    }
}
