using System.Reflection;
using Celly.Ast;
using Celly.Checking;
using Celly.Parsing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Minimal API query-string binder for a CEL <c>?filter=...</c> expression.
/// Automatically parses (and statically type-checks if a schema-backed <see cref="CelEnv"/> is registered in DI)
/// the incoming query parameter, throwing a <c>400 Bad Request</c> <see cref="BadHttpRequestException"/> on error.
/// </summary>
public sealed class CelFilter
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
}

/// <summary>
/// A single parsed clause from a <see cref="CelOrderBy"/> query parameter.
/// </summary>
public sealed record CelOrderByClauseInfo(string Expression, CelAbstractSyntax Ast, bool Descending);

/// <summary>
/// Minimal API query-string binder for a Google AIP-160 style CEL <c>?orderBy=...</c> (or <c>?order_by=...</c>)
/// expression (e.g., <c>"total desc, user.age asc"</c>).
/// </summary>
public sealed class CelOrderBy
{
    /// <summary>
    /// Shared empty ordering instance representing the absence of an <c>?orderBy=</c> query parameter.
    /// </summary>
    public static CelOrderBy Empty { get; } = new(rawExpression: null, clauses: []);

    private CelOrderBy(string? rawExpression, IReadOnlyList<CelOrderByClauseInfo> clauses)
    {
        RawExpression = rawExpression;
        Clauses = clauses;
    }

    /// <summary>
    /// Gets the raw <c>orderBy</c> query string, or <see langword="null"/> if not provided.
    /// </summary>
    public string? RawExpression { get; }

    /// <summary>
    /// Gets the ordered list of parsed ordering clauses.
    /// </summary>
    public IReadOnlyList<CelOrderByClauseInfo> Clauses { get; }

    /// <summary>
    /// Gets whether at least one ordering clause was supplied.
    /// </summary>
    public bool HasValue => Clauses.Count > 0;

    /// <summary>
    /// Parses (and optionally type-checks) a raw AIP-160 style CEL <c>orderBy</c> string.
    /// </summary>
    public static bool TryParse(string? raw, CelEnv? env, out CelOrderBy orderBy, out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            orderBy = Empty;
            error = null;
            return true;
        }

        if (!TrySplitClauses(raw, out List<(string Expr, bool Desc)> rawClauses, out error))
        {
            orderBy = Empty;
            return false;
        }

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        var parsedClauses = new List<CelOrderByClauseInfo>(rawClauses.Count);

        foreach ((string exprText, bool desc) in rawClauses)
        {
            ParseResult parsed = effectiveEnv.Parse(exprText);
            if (parsed.HasErrors || parsed.Ast is null)
            {
                orderBy = Empty;
                error = $"Invalid CEL orderBy clause '{exprText}': {string.Join("; ", parsed.Issues)}";
                return false;
            }

            if (env is not null && env.Settings.Declarations.Count > 0)
            {
                CheckResult check = env.Check(parsed.Ast);
                if (check.HasErrors)
                {
                    orderBy = Empty;
                    error = $"Invalid CEL orderBy clause '{exprText}': {string.Join("; ", check.Issues)}";
                    return false;
                }
            }

            parsedClauses.Add(new CelOrderByClauseInfo(exprText, parsed.Ast, desc));
        }

        orderBy = new CelOrderBy(raw, parsedClauses);
        error = null;
        return true;
    }

    /// <summary>
    /// ASP.NET Core Minimal API parameter binder entry point.
    /// </summary>
    public static ValueTask<CelOrderBy?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parameter);

        string paramName = parameter.Name ?? "orderBy";
        string? raw = null;
        if (context.Request.Query.TryGetValue(paramName, out var values))
        {
            raw = values.ToString();
        }
        else if (context.Request.Query.TryGetValue("orderBy", out var camelValues))
        {
            raw = camelValues.ToString();
        }
        else if (context.Request.Query.TryGetValue("order_by", out var snakeValues))
        {
            raw = snakeValues.ToString();
        }

        CelEnv? env = context.RequestServices?.GetService<CelEnv>();
        if (!TryParse(raw, env, out CelOrderBy orderBy, out string? error))
        {
            throw new BadHttpRequestException(error ?? "Invalid CEL orderBy.", StatusCodes.Status400BadRequest);
        }

        return ValueTask.FromResult<CelOrderBy?>(orderBy);
    }

    private static bool TrySplitClauses(
        string orderBy,
        out List<(string Expr, bool Desc)> clauses,
        out string? error)
    {
        clauses = [];
        int start = 0;
        int parenDepth = 0;
        int bracketDepth = 0;
        int braceDepth = 0;
        char quote = '\0';

        for (int i = 0; i < orderBy.Length; i++)
        {
            char ch = orderBy[i];
            if (quote != '\0')
            {
                if (ch == '\\' && i + 1 < orderBy.Length)
                {
                    i++;
                }
                else if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            switch (ch)
            {
                case '\'' or '"':
                    quote = ch;
                    break;
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    braceDepth--;
                    break;
                case ',' when parenDepth == 0 && bracketDepth == 0 && braceDepth == 0:
                    if (!TryParseClause(orderBy.AsSpan(start, i - start), out var clause, out error))
                    {
                        return false;
                    }

                    clauses.Add(clause);
                    start = i + 1;
                    break;
            }
        }

        if (!TryParseClause(orderBy.AsSpan(start), out var lastClause, out error))
        {
            return false;
        }

        clauses.Add(lastClause);
        error = null;
        return true;
    }

    private static bool TryParseClause(ReadOnlySpan<char> raw, out (string Expr, bool Desc) clause, out string? error)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.IsEmpty)
        {
            clause = default;
            error = "CEL orderBy expression contains an empty clause.";
            return false;
        }

        int lastSpace = -1;
        for (int i = trimmed.Length - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                lastSpace = i;
                break;
            }
        }

        if (lastSpace > 0)
        {
            ReadOnlySpan<char> suffix = trimmed[(lastSpace + 1)..];
            if (suffix.Equals("desc", StringComparison.OrdinalIgnoreCase))
            {
                clause = (trimmed[..lastSpace].TrimEnd().ToString(), true);
                error = null;
                return true;
            }

            if (suffix.Equals("asc", StringComparison.OrdinalIgnoreCase))
            {
                clause = (trimmed[..lastSpace].TrimEnd().ToString(), false);
                error = null;
                return true;
            }
        }

        clause = (trimmed.ToString(), false);
        error = null;
        return true;
    }
}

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
