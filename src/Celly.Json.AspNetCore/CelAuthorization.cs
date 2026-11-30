using System.Diagnostics;
using Celly.Values;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore;

/// <summary>
/// An <see cref="IAuthorizationRequirement"/> satisfied when a CEL expression evaluates to <c>true</c>
/// against the current <see cref="HttpContext"/>.
/// </summary>
public sealed class CelAuthorizationRequirement : IAuthorizationRequirement
{
    /// <summary>
    /// Creates a new <see cref="CelAuthorizationRequirement"/>.
    /// </summary>
    /// <param name="expression">A boolean CEL expression evaluated against <c>request</c>, <c>user</c>, and optionally <c>body</c>.</param>
    /// <param name="parseJsonBody">When <see langword="true"/>, buffers and parses the JSON request body into <c>body</c> before evaluation.</param>
    public CelAuthorizationRequirement(string expression, bool parseJsonBody = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        Expression = expression;
        ParseJsonBody = parseJsonBody;
    }

    /// <summary>
    /// Gets the CEL expression for this authorization requirement.
    /// </summary>
    public string Expression { get; }

    /// <summary>
    /// Gets whether the JSON request body should be buffered and parsed into <c>body</c>.
    /// </summary>
    public bool ParseJsonBody { get; }
}

/// <summary>
/// Evaluates <see cref="CelAuthorizationRequirement"/> policies using <see cref="ICelProgramCache"/>
/// and a lazy <see cref="HttpContextActivation"/>.
/// </summary>
public sealed class CelAuthorizationHandler(
    ICelProgramCache programCache,
    CellyJsonAspNetCoreOptions options,
    IHttpContextAccessor? httpContextAccessor = null) : AuthorizationHandler<CelAuthorizationRequirement>
{
    private readonly ICelProgramCache _programCache = programCache;
    private readonly CellyJsonAspNetCoreOptions _options = options;
    private readonly IHttpContextAccessor? _httpContextAccessor = httpContextAccessor;

    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CelAuthorizationRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);

        HttpContext? httpContext = context.Resource as HttpContext ?? _httpContextAccessor?.HttpContext;
        if (httpContext is null)
        {
            return;
        }

        using Activity? activity = CellyAspNetCoreTelemetry.StartEvaluationActivity("authorization", requirement.ParseJsonBody);
        long startTimestamp = Stopwatch.GetTimestamp();

        CelProgram program = _programCache.GetOrCompile(requirement.Expression);

        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(
            httpContext,
            parseJsonBody: requirement.ParseJsonBody,
            jsonOptions: _options.JsonOptions,
            maxJsonBodyBytes: _options.MaxJsonBodyBytes,
            cancellationToken: httpContext.RequestAborted).ConfigureAwait(false);

        CelValue result = _options.EvalLimits is null
            ? program.Eval(activation)
            : program.Eval(activation, _options.EvalLimits);

        CellyAspNetCoreTelemetry.RecordEvaluation(activity, "authorization", result, _options.EvalLimits is not null, startTimestamp);

        if (result is BoolValue { Value: true })
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary>
/// Extension methods for registering CEL authorization policies.
/// </summary>
public static class CelAuthorizationExtensions
{
    /// <summary>
    /// Adds a named authorization policy backed by a boolean CEL expression.
    /// </summary>
    public static AuthorizationBuilder AddCelPolicy(
        this AuthorizationBuilder builder,
        string policyName,
        string expression,
        bool parseJsonBody = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        return builder.AddPolicy(policyName, policy => policy.RequireCel(expression, parseJsonBody));
    }

    /// <summary>
    /// Adds a <see cref="CelAuthorizationRequirement"/> to an <see cref="AuthorizationPolicyBuilder"/>.
    /// </summary>
    public static AuthorizationPolicyBuilder RequireCel(
        this AuthorizationPolicyBuilder builder,
        string expression,
        bool parseJsonBody = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddRequirements(new CelAuthorizationRequirement(expression, parseJsonBody));
    }
}
