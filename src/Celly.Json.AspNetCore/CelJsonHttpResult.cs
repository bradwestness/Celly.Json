using System.Text.Json;
using Celly.Values;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore;

/// <summary>
/// An <see cref="IResult"/> that streams a <see cref="CelValue"/> directly to
/// <see cref="HttpResponse.BodyWriter"/> via <see cref="Utf8JsonWriter"/> and <see cref="CelJsonWriter"/>
/// without allocating an intermediate JSON string or byte array.
/// </summary>
public sealed class CelJsonHttpResult : IResult, IStatusCodeHttpResult, IContentTypeHttpResult
{
    private readonly CelValue _value;
    private readonly JsonWriterOptions _writerOptions;

    /// <summary>
    /// Creates a new <see cref="CelJsonHttpResult"/>.
    /// </summary>
    public CelJsonHttpResult(
        CelValue value,
        int statusCode = StatusCodes.Status200OK,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        StatusCode = statusCode;
        _writerOptions = writerOptions;
    }

    /// <inheritdoc />
    public int? StatusCode { get; }

    /// <inheritdoc />
    public string ContentType => "application/json; charset=utf-8";

    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.StatusCode = StatusCode ?? StatusCodes.Status200OK;
        httpContext.Response.ContentType = ContentType;

        using (var writer = new Utf8JsonWriter(httpContext.Response.BodyWriter, _writerOptions))
        {
            CelJsonWriter.Write(writer, _value);
        }

        await httpContext.Response.BodyWriter.FlushAsync(httpContext.RequestAborted).ConfigureAwait(false);
    }
}

/// <summary>
/// Extension methods on <see cref="IResultExtensions"/> for returning <see cref="CelValue"/> JSON responses.
/// </summary>
public static class CelJsonResultsExtensions
{
    /// <summary>
    /// Returns a zero-copy <see cref="CelJsonHttpResult"/> streaming <paramref name="value"/> directly
    /// to the HTTP response body as JSON.
    /// </summary>
    public static IResult CelJson(
        this IResultExtensions resultExtensions,
        CelValue value,
        int statusCode = StatusCodes.Status200OK,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(resultExtensions);
        return new CelJsonHttpResult(value, statusCode, writerOptions);
    }

    /// <summary>
    /// Returns a zero-DOM <see cref="CelJsonProjectedHttpResult"/> that streams <paramref name="source"/>
    /// (object or array of objects) projected and redacted according to <paramref name="options"/>
    /// directly to the HTTP response body.
    /// </summary>
    public static IResult CelProjectedJson(
        this IResultExtensions resultExtensions,
        JsonElement source,
        CelJsonProjectionOptions options,
        int statusCode = StatusCodes.Status200OK,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(resultExtensions);
        return new CelJsonProjectedHttpResult(source, options, statusCode, writerOptions);
    }

    /// <summary>
    /// Returns a zero-DOM <see cref="CelJsonProjectedHttpResult"/> that streams <paramref name="source"/>
    /// (object or array of objects) shaped by <paramref name="fields"/> and optional redaction rules
    /// directly to the HTTP response body.
    /// </summary>
    public static IResult CelProjectedJson(
        this IResultExtensions resultExtensions,
        JsonElement source,
        CelFields fields,
        IReadOnlySet<string>? redactPaths = null,
        bool omitRedacted = false,
        int statusCode = StatusCodes.Status200OK,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(resultExtensions);
        ArgumentNullException.ThrowIfNull(fields);
        CelJsonProjectionOptions options = fields.ToProjectionOptions(
            redactPaths: redactPaths,
            omitRedacted: omitRedacted);
        return new CelJsonProjectedHttpResult(source, options, statusCode, writerOptions);
    }
}
