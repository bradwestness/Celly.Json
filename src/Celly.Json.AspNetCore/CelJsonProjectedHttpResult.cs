using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore;

/// <summary>
/// An <see cref="IResult"/> that projects, redacts, and augments a <see cref="JsonElement"/> (object or array of objects)
/// directly to <see cref="HttpResponse.BodyWriter"/> via <see cref="Utf8JsonWriter"/> and <see cref="CelJsonProjector"/>
/// without allocating an intermediate JSON string or DOM tree.
/// </summary>
public sealed class CelJsonProjectedHttpResult : IResult, IStatusCodeHttpResult, IContentTypeHttpResult
{
    private readonly JsonElement _source;
    private readonly CelJsonProjectionOptions _options;
    private readonly JsonWriterOptions _writerOptions;

    /// <summary>
    /// Creates a new <see cref="CelJsonProjectedHttpResult"/>.
    /// </summary>
    /// <remarks>
    /// The <paramref name="source"/> element is cloned internally when needed so it remains valid
    /// even if the caller disposes its owning <see cref="JsonDocument"/> before ASP.NET Core executes the result.
    /// </remarks>
    public CelJsonProjectedHttpResult(
        JsonElement source,
        CelJsonProjectionOptions options,
        int statusCode = StatusCodes.Status200OK,
        JsonWriterOptions writerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (source.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            throw new ArgumentException(
                $"JSON response projection requires a JSON object or array root, got {source.ValueKind}.",
                nameof(source));
        }

        _source = source.Clone();
        _options = options;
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
            if (_source.ValueKind == JsonValueKind.Array)
            {
                CelJsonProjector.WriteArrayProjection(writer, _source, _options);
            }
            else
            {
                CelJsonProjector.WriteProjection(writer, _source, _options);
            }
        }

        await httpContext.Response.BodyWriter.FlushAsync(httpContext.RequestAborted).ConfigureAwait(false);
    }
}
