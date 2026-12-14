using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Celly.Json;

/// <summary>
/// High-performance, minimal-allocation asynchronous JSON streaming, CEL filtering, and projection pipelines
/// over <see cref="IAsyncEnumerable{T}"/>, <see cref="PipeReader"/>, <see cref="PipeWriter"/>, and <see cref="Stream"/>.
/// Reuses a single <see cref="JsonElementActivation"/> and pre-compiled <see cref="CelJsonProjector"/> plan
/// across the entire stream for HTTP chunked NDJSON, Kafka, Event Hubs, and messaging pipelines.
/// </summary>
public static class CelJsonStreaming
{
    /// <summary>
    /// Asynchronously filters a sequence of <see cref="JsonElement"/> items using a boolean CEL <paramref name="predicate"/>,
    /// skipping non-object elements and reusing a single <see cref="JsonElementActivation"/> across every item.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterAsync(
        IAsyncEnumerable<JsonElement> source,
        CelProgram predicate,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(predicate);

        return FilterCoreAsync(source, predicate, options ?? CelJsonStreamOptions.Default, cancellationToken);

        static async IAsyncEnumerable<JsonElement> FilterCoreAsync(
            IAsyncEnumerable<JsonElement> items,
            CelProgram pred,
            CelJsonStreamOptions opts,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var evaluator = new StreamRecordEvaluator(pred, projection: null, opts);
            await foreach (JsonElement item in items.WithCancellation(ct).ConfigureAwait(false))
            {
                if (evaluator.Matches(item))
                {
                    yield return item;
                }
            }
        }
    }

    /// <summary>
    /// Asynchronously streams UTF-8 newline-delimited JSON (NDJSON) records directly from a <see cref="PipeReader"/>
    /// with zero intermediate string decoding, yielding detached <see cref="JsonElement"/> clones matching <paramref name="predicate"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterLinesAsync(
        PipeReader reader,
        CelProgram predicate,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(predicate);

        return CelJsonPipeLineProcessor.EnumeratePipeLinesAsync(
            reader,
            predicate,
            projection: null,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams UTF-8 newline-delimited JSON (NDJSON) records from a <see cref="Stream"/>,
    /// yielding detached <see cref="JsonElement"/> clones matching <paramref name="predicate"/> without closing <paramref name="utf8Ndjson"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterLinesAsync(
        Stream utf8Ndjson,
        CelProgram predicate,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Ndjson);
        ArgumentNullException.ThrowIfNull(predicate);

        return EnumerateStreamLinesAsync(
            utf8Ndjson,
            predicate,
            projection: null,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously filters (when <paramref name="predicate"/> is provided) and projects a sequence of
    /// <see cref="JsonElement"/> objects using <see cref="CelJsonProjectionOptions"/>, yielding detached projected
    /// <see cref="JsonElement"/> records with a single reused activation, projection plan, and <see cref="Utf8JsonWriter"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> ProjectAsync(
        IAsyncEnumerable<JsonElement> source,
        CelJsonProjectionOptions projection,
        CelProgram? predicate = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(projection);

        return ProjectCoreAsync(source, projection, predicate, options ?? CelJsonStreamOptions.Default, cancellationToken);

        static async IAsyncEnumerable<JsonElement> ProjectCoreAsync(
            IAsyncEnumerable<JsonElement> items,
            CelJsonProjectionOptions proj,
            CelProgram? pred,
            CelJsonStreamOptions opts,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var evaluator = new StreamRecordEvaluator(pred, proj, opts);
            var buffer = new ArrayBufferWriter<byte>(256);
            using var writer = new Utf8JsonWriter(buffer, opts.WriterOptions);

            await foreach (JsonElement item in items.WithCancellation(ct).ConfigureAwait(false))
            {
                if (evaluator.Matches(item))
                {
                    yield return evaluator.ProjectDetached(item, buffer, writer, opts.DocumentOptions);
                }
            }
        }
    }

    /// <summary>
    /// Asynchronously reads UTF-8 NDJSON records from a <see cref="PipeReader"/>, filters them with optional
    /// <paramref name="predicate"/>, projects them via <paramref name="projection"/>, and yields detached projected
    /// <see cref="JsonElement"/> records.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> ProjectLinesAsync(
        PipeReader reader,
        CelJsonProjectionOptions projection,
        CelProgram? predicate = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(projection);

        return CelJsonPipeLineProcessor.EnumeratePipeLinesAsync(
            reader,
            predicate,
            projection,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously reads UTF-8 NDJSON records from a <see cref="Stream"/>, filters them with optional
    /// <paramref name="predicate"/>, projects them via <paramref name="projection"/>, and yields detached projected
    /// <see cref="JsonElement"/> records without closing <paramref name="utf8Ndjson"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> ProjectLinesAsync(
        Stream utf8Ndjson,
        CelJsonProjectionOptions projection,
        CelProgram? predicate = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Ndjson);
        ArgumentNullException.ThrowIfNull(projection);

        return EnumerateStreamLinesAsync(
            utf8Ndjson,
            predicate,
            projection,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously filters and/or projects <paramref name="source"/> and writes matching JSON objects directly
    /// as UTF-8 newline-delimited JSON (NDJSON) to <paramref name="writer"/> with zero intermediate re-parsing.
    /// Returns the number of records written.
    /// </summary>
    public static ValueTask<long> WriteNdjsonAsync(
        PipeWriter writer,
        IAsyncEnumerable<JsonElement> source,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(source);

        CelJsonStreamOptions resolved = ResolveNdjsonOptions(options);
        return CelJsonEnumerableStreamWriter.WriteNdjsonFromEnumerableAsync(writer, source, predicate, projection, resolved, cancellationToken);
    }

    /// <summary>
    /// Streams UTF-8 NDJSON directly from <paramref name="reader"/> to <paramref name="writer"/>, applying optional
    /// CEL filtering and zero-DOM projection per record with a single reused activation and <see cref="Utf8JsonWriter"/>.
    /// Returns the number of records written.
    /// </summary>
    public static ValueTask<long> WriteNdjsonAsync(
        PipeWriter writer,
        PipeReader reader,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);

        CelJsonStreamOptions resolved = ResolveNdjsonOptions(options);
        return CelJsonPipeLineProcessor.WriteNdjsonFromPipeAsync(writer, reader, predicate, projection, resolved, cancellationToken);
    }

    /// <summary>
    /// Asynchronously filters and/or projects <paramref name="source"/> and writes matching JSON objects
    /// as UTF-8 NDJSON to <paramref name="destination"/> without closing <paramref name="destination"/>.
    /// Returns the number of records written.
    /// </summary>
    public static async ValueTask<long> WriteNdjsonAsync(
        Stream destination,
        IAsyncEnumerable<JsonElement> source,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);

        CelJsonStreamOptions resolved = ResolveNdjsonOptions(options);
        PipeWriter pipeWriter = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        Exception? failure = null;
        try
        {
            return await CelJsonEnumerableStreamWriter.WriteNdjsonFromEnumerableAsync(pipeWriter, source, predicate, projection, resolved, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            await pipeWriter.CompleteAsync(failure).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Streams UTF-8 NDJSON from <paramref name="utf8Ndjson"/> to <paramref name="destination"/>, applying optional
    /// CEL filtering and zero-DOM projection per record without closing either stream.
    /// Returns the number of records written.
    /// </summary>
    public static async ValueTask<long> WriteNdjsonAsync(
        Stream destination,
        Stream utf8Ndjson,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(utf8Ndjson);

        CelJsonStreamOptions resolved = ResolveNdjsonOptions(options);
        PipeReader pipeReader = PipeReader.Create(utf8Ndjson, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter pipeWriter = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        Exception? failure = null;
        try
        {
            return await CelJsonPipeLineProcessor.WriteNdjsonFromPipeAsync(pipeWriter, pipeReader, predicate, projection, resolved, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            await pipeReader.CompleteAsync(failure).ConfigureAwait(false);
            await pipeWriter.CompleteAsync(failure).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asynchronously filters and/or projects <paramref name="source"/> and streams matching JSON objects directly
    /// as a single UTF-8 JSON array (<c>[...]</c>) to <paramref name="writer"/>.
    /// Returns the number of records written.
    /// </summary>
    public static ValueTask<long> WriteJsonArrayAsync(
        PipeWriter writer,
        IAsyncEnumerable<JsonElement> source,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(source);

        return CelJsonEnumerableStreamWriter.WriteJsonArrayFromEnumerableAsync(
            writer,
            source,
            predicate,
            projection,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously reads UTF-8 NDJSON from <paramref name="reader"/>, applies optional CEL filtering and projection,
    /// and streams matching JSON objects directly as a single UTF-8 JSON array (<c>[...]</c>) to <paramref name="writer"/>.
    /// Returns the number of records written.
    /// </summary>
    public static ValueTask<long> WriteJsonArrayAsync(
        PipeWriter writer,
        PipeReader reader,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);

        return CelJsonPipeLineProcessor.WriteJsonArrayFromPipeAsync(
            writer,
            reader,
            predicate,
            projection,
            options ?? CelJsonStreamOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// Asynchronously filters and/or projects <paramref name="source"/> and streams matching JSON objects
    /// as a single UTF-8 JSON array (<c>[...]</c>) to <paramref name="destination"/> without closing <paramref name="destination"/>.
    /// Returns the number of records written.
    /// </summary>
    public static async ValueTask<long> WriteJsonArrayAsync(
        Stream destination,
        IAsyncEnumerable<JsonElement> source,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);

        PipeWriter pipeWriter = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        Exception? failure = null;
        try
        {
            return await CelJsonEnumerableStreamWriter.WriteJsonArrayFromEnumerableAsync(
                pipeWriter,
                source,
                predicate,
                projection,
                options ?? CelJsonStreamOptions.Default,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            await pipeWriter.CompleteAsync(failure).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asynchronously reads UTF-8 NDJSON from <paramref name="utf8Ndjson"/>, applies optional CEL filtering and projection,
    /// and streams matching JSON objects as a single UTF-8 JSON array (<c>[...]</c>) to <paramref name="destination"/>
    /// without closing either stream. Returns the number of records written.
    /// </summary>
    public static async ValueTask<long> WriteJsonArrayAsync(
        Stream destination,
        Stream utf8Ndjson,
        CelProgram? predicate = null,
        CelJsonProjectionOptions? projection = null,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(utf8Ndjson);

        PipeReader pipeReader = PipeReader.Create(utf8Ndjson, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter pipeWriter = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        Exception? failure = null;
        try
        {
            return await CelJsonPipeLineProcessor.WriteJsonArrayFromPipeAsync(
                pipeWriter,
                pipeReader,
                predicate,
                projection,
                options ?? CelJsonStreamOptions.Default,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            await pipeReader.CompleteAsync(failure).ConfigureAwait(false);
            await pipeWriter.CompleteAsync(failure).ConfigureAwait(false);
        }
    }

    private static CelJsonStreamOptions ResolveNdjsonOptions(CelJsonStreamOptions? options)
    {
        CelJsonStreamOptions resolved = options ?? CelJsonStreamOptions.Default;
        if (resolved.WriterOptions.Indented)
        {
            throw new ArgumentException(
                "NDJSON output does not support indented formatting (JsonWriterOptions.Indented must be false).",
                nameof(options));
        }

        return resolved;
    }

    private static async IAsyncEnumerable<JsonElement> EnumerateStreamLinesAsync(
        Stream utf8Ndjson,
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        PipeReader reader = PipeReader.Create(utf8Ndjson, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            await foreach (JsonElement item in CelJsonPipeLineProcessor.EnumeratePipeLinesAsync(reader, predicate, projection, options, cancellationToken)
                .ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }
}
