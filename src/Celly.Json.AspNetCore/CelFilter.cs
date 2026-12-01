using System.Reflection;
using Celly.Ast;
using Celly.Checking;
using Celly.Parsing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Endpoint metadata describing a bound <see cref="CelFilter"/> or <see cref="CelOrderBy"/> query parameter
/// for OpenAPI document generators and API explorers.
/// </summary>
public sealed record CelQueryParameterMetadata(
    string ParameterName,
    string Kind,
    string SchemaType,
    string Description,
    string Example,
    bool Required = false);

/// <summary>
/// Minimal API query-string binder for a CEL <c>?filter=...</c> expression.
/// Automatically parses (and statically type-checks if a schema-backed <see cref="CelEnv"/> is registered in DI)
/// the incoming query parameter, throwing a <c>400 Bad Request</c> <see cref="BadHttpRequestException"/> on error.
/// </summary>
public sealed class CelFilter : IEndpointParameterMetadataProvider
{
    /// <summary>
    /// Shared empty filter instance representing the absence of a <c>?filter=</c> query parameter.
    /// </summary>
    public static CelFilter Empty { get; } = new(expression: null, ast: null);

    private CelFilter(string? expression, CelAbstractSyntax? ast)
    {
        Expression = expression;
        Ast = ast;
    }

    /// <summary>
    /// Gets the raw CEL filter expression text, or <see langword="null"/> if not provided.
    /// </summary>
    public string? Expression { get; }

    /// <summary>
    /// Gets the parsed (and optionally type-checked) <see cref="CelAbstractSyntax"/>,
    /// or <see langword="null"/> if no filter was provided.
    /// </summary>
    public CelAbstractSyntax? Ast { get; }

    /// <summary>
    /// Gets whether a CEL filter expression was supplied.
    /// </summary>
    public bool HasValue => Ast is not null;

    /// <summary>
    /// Parses (and optionally type-checks) a raw CEL filter string into a <see cref="CelFilter"/>.
    /// </summary>
    public static bool TryParse(string? raw, CelEnv? env, out CelFilter filter, out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            filter = Empty;
            error = null;
            return true;
        }

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        ParseResult parsed = effectiveEnv.Parse(raw);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            filter = Empty;
            error = $"Invalid CEL filter: {string.Join("; ", parsed.Issues)}";
            return false;
        }

        if (env is not null && env.Settings.Declarations.Count > 0)
        {
            CheckResult check = env.Check(parsed.Ast);
            if (check.HasErrors)
            {
                filter = Empty;
                error = $"Invalid CEL filter: {string.Join("; ", check.Issues)}";
                return false;
            }
        }

        filter = new CelFilter(raw, parsed.Ast);
        error = null;
        return true;
    }

    /// <summary>
    /// ASP.NET Core Minimal API parameter binder entry point.
    /// </summary>
    public static ValueTask<CelFilter?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parameter);

        string paramName = parameter.Name ?? "filter";
        string? raw = context.Request.Query.TryGetValue(paramName, out var values)
            ? values.ToString()
            : (!string.Equals(paramName, "filter", StringComparison.OrdinalIgnoreCase) &&
               context.Request.Query.TryGetValue("filter", out var fallbackValues)
                ? fallbackValues.ToString()
                : null);

        CelEnv? env = context.RequestServices?.GetService<CelEnv>();
        if (!TryParse(raw, env, out CelFilter filter, out string? error))
        {
            throw new BadHttpRequestException(error ?? "Invalid CEL filter.", StatusCodes.Status400BadRequest);
        }

        return ValueTask.FromResult<CelFilter?>(filter);
    }

    /// <summary>
    /// Populates OpenAPI / endpoint metadata describing this <see cref="CelFilter"/> query parameter.
    /// </summary>
    public static void PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(builder);

        string name = parameter.Name ?? "filter";
        builder.Metadata.Add(new CelQueryParameterMetadata(
            ParameterName: name,
            Kind: "filter",
            SchemaType: "string",
            Description: "Google Common Expression Language (CEL) boolean filter predicate.",
            Example: "user.age >= 18 && status == 'active'",
            Required: false));
    }
}
