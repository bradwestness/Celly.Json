using System.IO.Pipelines;
using System.Text.Json;
using Celly.Interpreter;

namespace Celly.Json;

/// <summary>
/// Ergonomic async streaming filter and projection extension methods on <see cref="CelProgram"/>
/// for <see cref="IAsyncEnumerable{T}"/>, <see cref="PipeReader"/>, and <see cref="Stream"/> pipelines.
/// </summary>
public static class CelJsonStreamExtensions
{
    /// <summary>
    /// Asynchronously filters <paramref name="source"/> using a boolean CEL <paramref name="predicate"/>,
    /// reusing a single <see cref="JsonElementActivation"/> across every element.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterJsonAsync(
        this CelProgram predicate,
        IAsyncEnumerable<JsonElement> source,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        IActivation? fallback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(source);

        CelJsonStreamOptions streamOptions = BuildOptions(options, limits, default, fallback, CelJsonStreamOptions.DefaultMaxLineBytes);
        return CelJsonStreaming.FilterAsync(source, predicate, streamOptions, cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams UTF-8 newline-delimited JSON (NDJSON) objects from <paramref name="reader"/>
    /// with zero intermediate string decoding, yielding detached <see cref="JsonElement"/> clones matching <paramref name="predicate"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterJsonLinesAsync(
        this CelProgram predicate,
        PipeReader reader,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        JsonDocumentOptions documentOptions = default,
        IActivation? fallback = null,
        int maxLineBytes = CelJsonStreamOptions.DefaultMaxLineBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(reader);

        CelJsonStreamOptions streamOptions = BuildOptions(options, limits, documentOptions, fallback, maxLineBytes);
        return CelJsonStreaming.FilterLinesAsync(reader, predicate, streamOptions, cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams UTF-8 newline-delimited JSON (NDJSON) objects from <paramref name="utf8Ndjson"/>,
    /// yielding detached <see cref="JsonElement"/> clones matching <paramref name="predicate"/> without closing <paramref name="utf8Ndjson"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterJsonLinesAsync(
        this CelProgram predicate,
        Stream utf8Ndjson,
        CelJsonOptions? options = null,
        EvalLimits? limits = null,
        JsonDocumentOptions documentOptions = default,
        IActivation? fallback = null,
        int maxLineBytes = CelJsonStreamOptions.DefaultMaxLineBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(utf8Ndjson);

        CelJsonStreamOptions streamOptions = BuildOptions(options, limits, documentOptions, fallback, maxLineBytes);
        return CelJsonStreaming.FilterLinesAsync(utf8Ndjson, predicate, streamOptions, cancellationToken);
    }

    /// <summary>
    /// Asynchronously filters <paramref name="source"/> using <paramref name="predicate"/> and projects each matching
    /// object via <paramref name="projection"/>, reusing a single activation and pre-compiled projection plan.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterAndProjectJsonAsync(
        this CelProgram predicate,
        IAsyncEnumerable<JsonElement> source,
        CelJsonProjectionOptions projection,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(projection);

        return CelJsonStreaming.ProjectAsync(source, projection, predicate, options, cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams UTF-8 NDJSON from <paramref name="reader"/>, filters records using <paramref name="predicate"/>,
    /// and yields detached <see cref="JsonElement"/> projections shaped by <paramref name="projection"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterAndProjectJsonLinesAsync(
        this CelProgram predicate,
        PipeReader reader,
        CelJsonProjectionOptions projection,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(projection);

        return CelJsonStreaming.ProjectLinesAsync(reader, projection, predicate, options, cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams UTF-8 NDJSON from <paramref name="utf8Ndjson"/>, filters records using <paramref name="predicate"/>,
    /// and yields detached <see cref="JsonElement"/> projections shaped by <paramref name="projection"/> without closing <paramref name="utf8Ndjson"/>.
    /// </summary>
    public static IAsyncEnumerable<JsonElement> FilterAndProjectJsonLinesAsync(
        this CelProgram predicate,
        Stream utf8Ndjson,
        CelJsonProjectionOptions projection,
        CelJsonStreamOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(utf8Ndjson);
        ArgumentNullException.ThrowIfNull(projection);

        return CelJsonStreaming.ProjectLinesAsync(utf8Ndjson, projection, predicate, options, cancellationToken);
    }

    private static CelJsonStreamOptions BuildOptions(
        CelJsonOptions? options,
        EvalLimits? limits,
        JsonDocumentOptions documentOptions,
        IActivation? fallback,
        int maxLineBytes)
    {
        if (options is null &&
            limits is null &&
            fallback is null &&
            documentOptions.Equals(default) &&
            maxLineBytes == CelJsonStreamOptions.DefaultMaxLineBytes)
        {
            return CelJsonStreamOptions.Default;
        }

        return new CelJsonStreamOptions
        {
            JsonOptions = options,
            EvalLimits = limits,
            DocumentOptions = documentOptions,
            Fallback = fallback,
            MaxLineBytes = maxLineBytes,
        };
    }
}
