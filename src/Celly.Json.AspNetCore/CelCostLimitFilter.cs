using Celly.Ast;
using Celly.Checking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Minimal API <see cref="IEndpointFilter"/> that enforces a static CEL cost budget using
/// <see cref="CelEnv.EstimateCost"/> and an <see cref="ICostEstimator"/> (such as
/// <see cref="JsonSchemaTypeProvider.CostEstimator"/>) before executing the endpoint handler.
/// Over-budget expressions are rejected with an RFC 9457 <c>ProblemDetails</c> response.
/// </summary>
public sealed class CelCostLimitFilter : IEndpointFilter
{
    private readonly ulong _maxCost;
    private readonly ICostEstimator? _costEstimator;
    private readonly CelEnv? _env;
    private readonly bool _rejectUnbounded;
    private readonly int _statusCode;
    private readonly string _queryParameterName;

    /// <summary>
    /// Creates a new <see cref="CelCostLimitFilter"/>.
    /// </summary>
    public CelCostLimitFilter(
        ulong maxCost,
        ICostEstimator? costEstimator = null,
        CelEnv? env = null,
        bool rejectUnbounded = true,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        string queryParameterName = "filter")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryParameterName);
        _maxCost = maxCost;
        _costEstimator = costEstimator;
        _env = env;
        _rejectUnbounded = rejectUnbounded;
        _statusCode = statusCode;
        _queryParameterName = queryParameterName;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        HttpContext httpContext = context.HttpContext;
        CelEnv effectiveEnv = _env ?? httpContext.RequestServices?.GetService<CelEnv>() ?? CelEnv.Default;
        ICostEstimator? estimator = _costEstimator
            ?? httpContext.RequestServices?.GetService<ICostEstimator>()
            ?? httpContext.RequestServices?.GetService<JsonSchemaCostEstimator>();

        IResult? rejection = ValidateBoundArguments(context.Arguments, effectiveEnv, estimator)
            ?? ValidateRawQueryParameter(httpContext, context.Arguments, effectiveEnv, estimator);

        if (rejection is not null)
        {
            return rejection;
        }

        return await next(context).ConfigureAwait(false);
    }

    private IResult? ValidateBoundArguments(
        IList<object?> arguments,
        CelEnv env,
        ICostEstimator? estimator)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            switch (arguments[i])
            {
                case CelFilter { HasValue: true, Ast: not null } filter:
                    if (CheckAstCost(filter.Ast, env, estimator) is { } filterRejection)
                    {
                        return filterRejection;
                    }

                    break;

                case CelOrderBy { HasValue: true } orderBy:
                    foreach (CelOrderByClauseInfo clause in orderBy.Clauses)
                    {
                        if (CheckAstCost(clause.Ast, env, estimator) is { } orderRejection)
                        {
                            return orderRejection;
                        }
                    }

                    break;
            }
        }

        return null;
    }

    private IResult? ValidateRawQueryParameter(
        HttpContext httpContext,
        IList<object?> arguments,
        CelEnv env,
        ICostEstimator? estimator)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] is CelFilter)
            {
                return null;
            }
        }

        if (!httpContext.Request.Query.TryGetValue(_queryParameterName, out var values))
        {
            return null;
        }

        string raw = values.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!CelFilter.TryParse(raw, env, out CelFilter filter, out string? error))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid CEL query",
                detail: error ?? "Invalid CEL filter.");
        }

        return filter.Ast is not null ? CheckAstCost(filter.Ast, env, estimator) : null;
    }

    private IResult? CheckAstCost(CelAbstractSyntax ast, CelEnv env, ICostEstimator? estimator)
    {
        CostEstimate estimate;
        if (!ast.IsChecked)
        {
            CheckResult check = env.Check(ast);
            if (check.HasErrors)
            {
                if (!_rejectUnbounded)
                {
                    return null;
                }

                CellyAspNetCoreTelemetry.RecordCostLimitRejection("cost_limit_filter");
                return Results.Problem(
                    statusCode: _statusCode,
                    title: "CEL expression exceeds cost budget",
                    detail: $"CEL expression could not be statically bounded (maximum allowed: {_maxCost}).",
                    extensions: new Dictionary<string, object?>
                    {
                        ["maxAllowedCost"] = _maxCost,
                        ["estimatedMaxCost"] = ulong.MaxValue,
                        ["isUnbounded"] = true,
                    });
            }
        }

        estimate = env.EstimateCost(ast, estimator);
        bool overBudget = (_rejectUnbounded && estimate.IsUnbounded) || estimate.Max > _maxCost;
        if (!overBudget)
        {
            return null;
        }

        CellyAspNetCoreTelemetry.RecordCostLimitRejection("cost_limit_filter");

        string detail = estimate.IsUnbounded
            ? $"CEL expression has unbounded estimated cost (maximum allowed: {_maxCost})."
            : $"CEL expression estimated maximum cost ({estimate.Max}) exceeds the allowed budget ({_maxCost}).";

        return Results.Problem(
            statusCode: _statusCode,
            title: "CEL expression exceeds cost budget",
            detail: detail,
            extensions: new Dictionary<string, object?>
            {
                ["maxAllowedCost"] = _maxCost,
                ["estimatedMaxCost"] = estimate.Max,
                ["isUnbounded"] = estimate.IsUnbounded,
            });
    }
}

/// <summary>
/// Extension methods for attaching <see cref="CelCostLimitFilter"/> to Minimal API endpoints and groups.
/// </summary>
public static class CelCostLimitExtensions
{
    /// <summary>
    /// Enforces a static CEL cost budget on <see cref="CelFilter"/>, <see cref="CelOrderBy"/>, or raw
    /// query-string CEL expressions before executing this endpoint.
    /// </summary>
    public static RouteHandlerBuilder WithCelCostLimit(
        this RouteHandlerBuilder builder,
        ulong maxCost,
        ICostEstimator? costEstimator = null,
        CelEnv? env = null,
        bool rejectUnbounded = true,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        string queryParameterName = "filter")
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new CelCostLimitFilter(maxCost, costEstimator, env, rejectUnbounded, statusCode, queryParameterName));
    }

    /// <summary>
    /// Enforces a static CEL cost budget on <see cref="CelFilter"/>, <see cref="CelOrderBy"/>, or raw
    /// query-string CEL expressions before executing any endpoint in this group.
    /// </summary>
    public static RouteGroupBuilder WithCelCostLimit(
        this RouteGroupBuilder builder,
        ulong maxCost,
        ICostEstimator? costEstimator = null,
        CelEnv? env = null,
        bool rejectUnbounded = true,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        string queryParameterName = "filter")
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new CelCostLimitFilter(maxCost, costEstimator, env, rejectUnbounded, statusCode, queryParameterName));
    }
}
