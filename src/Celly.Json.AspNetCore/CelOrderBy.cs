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
/// A single parsed clause from a <see cref="CelOrderBy"/> query parameter.
/// </summary>
public sealed record CelOrderByClauseInfo(string Expression, CelAbstractSyntax Ast, bool Descending);

/// <summary>
/// Minimal API query-string binder for a Google AIP-160 style CEL <c>?orderBy=...</c> (or <c>?order_by=...</c>)
/// expression (e.g., <c>"total desc, user.age asc"</c>).
/// </summary>
public sealed class CelOrderBy : IEndpointParameterMetadataProvider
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

    /// <summary>
    /// Populates OpenAPI / endpoint metadata describing this <see cref="CelOrderBy"/> query parameter.
    /// </summary>
    public static void PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(builder);

        string name = parameter.Name ?? "orderBy";
        builder.Metadata.Add(new CelQueryParameterMetadata(
            ParameterName: name,
            Kind: "orderBy",
            SchemaType: "string",
            Description: "Comma-separated Google AIP-160 style CEL ordering clauses (e.g., 'total desc, user.age asc').",
            Example: "createdAt desc, id asc",
            Required: false));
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
