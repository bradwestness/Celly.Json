using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Minimal API <see cref="IEndpointFilter"/> that converts CEL query/evaluation errors
/// (<see cref="BadHttpRequestException"/>, <see cref="CelEvaluationException"/>, and
/// <c>Celly.Json.Query.CelQueryTranslationException</c>) into RFC 9457 <c>400 Bad Request</c>
/// <c>ProblemDetails</c> responses.
/// </summary>
public sealed class CelProblemDetailsFilter : IEndpointFilter
{
    private const string QueryTranslationExceptionName = "Celly.Json.Query.CelQueryTranslationException";

    /// <summary>
    /// Shared singleton instance of <see cref="CelProblemDetailsFilter"/>.
    /// </summary>
    public static CelProblemDetailsFilter Instance { get; } = new();

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status400BadRequest)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid CEL query",
                detail: ex.Message);
        }
        catch (CelEvaluationException ex)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "CEL evaluation failed",
                detail: ex.Message);
        }
        catch (InvalidOperationException ex) when (string.Equals(ex.GetType().FullName, QueryTranslationExceptionName, StringComparison.Ordinal))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid CEL query",
                detail: ex.Message);
        }
    }
}

/// <summary>
/// Extension methods for attaching <see cref="CelProblemDetailsFilter"/> to Minimal API endpoints and groups.
/// </summary>
public static class CelProblemDetailsExtensions
{
    /// <summary>
    /// Converts CEL query translation, binding, and evaluation errors thrown by this endpoint
    /// into RFC 9457 <c>400 Bad Request</c> <c>ProblemDetails</c> responses.
    /// </summary>
    public static RouteHandlerBuilder WithCelProblemDetails(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(CelProblemDetailsFilter.Instance);
    }

    /// <summary>
    /// Converts CEL query translation, binding, and evaluation errors thrown by endpoints in this group
    /// into RFC 9457 <c>400 Bad Request</c> <c>ProblemDetails</c> responses.
    /// </summary>
    public static RouteGroupBuilder WithCelProblemDetails(this RouteGroupBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(CelProblemDetailsFilter.Instance);
    }
}
