using System.Diagnostics;
using Celly.Values;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore;

/// <summary>
/// A Minimal API <see cref="IEndpointFilter"/> that guards an endpoint with a boolean CEL expression
/// evaluated lazily against <c>request</c>, <c>user</c>, and optionally <c>body</c>.
/// </summary>
public sealed class CelEndpointFilter : IEndpointFilter
{
    private readonly string _expression;
    private readonly int _failureStatusCode;
    private readonly string _failureMessage;
    private readonly bool _parseJsonBody;

    /// <summary>
    /// Creates a new <see cref="CelEndpointFilter"/>.
    /// </summary>
    public CelEndpointFilter(
        string expression,
        int failureStatusCode = StatusCodes.Status403Forbidden,
        string? failureMessage = null,
        bool parseJsonBody = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        _expression = expression;
        _failureStatusCode = failureStatusCode;
        _failureMessage = failureMessage ?? "Request did not satisfy the required CEL policy.";
        _parseJsonBody = parseJsonBody;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        HttpContext httpContext = context.HttpContext;
        ICelProgramCache? cache = httpContext.RequestServices.GetService<ICelProgramCache>();
        CellyJsonAspNetCoreOptions options = httpContext.RequestServices.GetService<CellyJsonAspNetCoreOptions>()
            ?? CellyJsonAspNetCoreOptions.Default;

        using Activity? activity = CellyAspNetCoreTelemetry.StartEvaluationActivity("endpoint_filter", _parseJsonBody);
        long startTimestamp = Stopwatch.GetTimestamp();

        CelProgram program = cache is not null
            ? cache.GetOrCompile(_expression)
            : CelEnv.Default.Compile(_expression);

        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(
            httpContext,
            parseJsonBody: _parseJsonBody,
            jsonOptions: options.JsonOptions,
            maxJsonBodyBytes: options.MaxJsonBodyBytes,
            cancellationToken: httpContext.RequestAborted).ConfigureAwait(false);

        CelValue result = options.EvalLimits is null
            ? program.Eval(activation)
            : program.Eval(activation, options.EvalLimits);

        CellyAspNetCoreTelemetry.RecordEvaluation(activity, "endpoint_filter", result, options.EvalLimits is not null, startTimestamp);

        if (result is BoolValue { Value: true })
        {
            return await next(context).ConfigureAwait(false);
        }

        return Results.Problem(
            statusCode: _failureStatusCode,
            detail: _failureMessage);
    }
}

/// <summary>
/// Extension methods for attaching CEL endpoint filters to Minimal API routes and route groups.
/// </summary>
public static class CelEndpointExtensions
{
    /// <summary>
    /// Requires <paramref name="expression"/> to evaluate to <c>true</c> before invoking the endpoint handler.
    /// </summary>
    public static RouteHandlerBuilder RequireCel(
        this RouteHandlerBuilder builder,
        string expression,
        int failureStatusCode = StatusCodes.Status403Forbidden,
        string? failureMessage = null,
        bool parseJsonBody = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new CelEndpointFilter(expression, failureStatusCode, failureMessage, parseJsonBody));
    }

    /// <summary>
    /// Requires <paramref name="expression"/> to evaluate to <c>true</c> for every endpoint in the route group.
    /// </summary>
    public static RouteGroupBuilder RequireCel(
        this RouteGroupBuilder builder,
        string expression,
        int failureStatusCode = StatusCodes.Status403Forbidden,
        string? failureMessage = null,
        bool parseJsonBody = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new CelEndpointFilter(expression, failureStatusCode, failureMessage, parseJsonBody));
    }
}
