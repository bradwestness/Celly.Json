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
}
