using System.Text;
using Celly.Ast;
using Celly.Parsing;
using Celly.Types;

namespace Celly.Json.Query;

/// <summary>
/// Direction for keyset / cursor pagination relative to the cursor row.
/// </summary>
public enum CelKeysetDirection
{
    /// <summary>
    /// Forward pagination: fetch rows strictly after the cursor in the specified <c>ORDER BY</c> order.
    /// </summary>
    After = 0,

    /// <summary>
    /// Backward pagination: fetch rows strictly before the cursor in the specified <c>ORDER BY</c> order.
    /// </summary>
    Before = 1,
}

/// <summary>
/// Translates Google AIP-160 style CEL <c>order_by</c> clauses and cursor values into deterministic
/// keyset pagination SQL <c>WHERE</c> predicates, avoiding slow <c>OFFSET</c> scans on large tables.
/// </summary>
internal static class CelKeysetPaginator
{
    internal static CelSqlQuery TranslateCore(
        string orderBy,
        IReadOnlyList<object?> cursorValues,
        ICelQueryDialect dialect,
        CelKeysetDirection direction,
        CelEnv? env,
        string rootSource,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping,
        int parameterStartIndex)
    {
        ArgumentNullException.ThrowIfNull(cursorValues);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);
        ArgumentOutOfRangeException.ThrowIfNegative(parameterStartIndex);

        List<CelOrderByClause> clauses = CelOrderByParser.Parse(orderBy);
        if (cursorValues.Count != clauses.Count)
        {
            throw new CelQueryTranslationException(
                $"Keyset cursor value count ({cursorValues.Count}) must match ORDER BY clause count ({clauses.Count}).");
        }

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        var keySqls = new string[clauses.Count];
        var paramNames = new string[clauses.Count];
        var parameters = new List<CelQueryParameter>(clauses.Count);
        bool allSameDirection = true;
        bool firstDesc = clauses[0].Descending;

        for (int i = 0; i < clauses.Count; i++)
        {
            object? cursorVal = cursorValues[i]
                ?? throw new CelQueryTranslationException(
                    $"Keyset cursor value at index {i} for clause '{clauses[i].Expression}' cannot be null.");

            CelOrderByClause clause = clauses[i];
            if (clause.Descending != firstDesc)
            {
                allSameDirection = false;
            }

            CelQueryValueKind cursorKind = InferValueKind(cursorVal);
            keySqls[i] = TranslateKeyExpression(
                clause.Expression,
                cursorKind,
                dialect,
                effectiveEnv,
                env,
                rootSource,
                stripRootVariable,
                policy,
                mapping);

            string paramName = dialect.FormatParameterName(parameterStartIndex + i);
            paramNames[i] = paramName;
            parameters.Add(new CelQueryParameter(paramName, NormalizeParameterValue(cursorVal)));
        }

        string whereClause = BuildKeysetPredicate(clauses, keySqls, paramNames, dialect, direction, allSameDirection);
        return new CelSqlQuery(whereClause, parameters);
    }

    private static string BuildKeysetPredicate(
        List<CelOrderByClause> clauses,
        string[] keySqls,
        string[] paramNames,
        ICelQueryDialect dialect,
        CelKeysetDirection direction,
        bool allSameDirection)
    {
        if (clauses.Count == 1)
        {
            string op = ComparisonOperator(clauses[0].Descending, direction);
            return $"({keySqls[0]} {op} {paramNames[0]})";
        }

        if (allSameDirection && dialect.SupportsRowValueComparison)
        {
            string op = ComparisonOperator(clauses[0].Descending, direction);
            return $"(({string.Join(", ", keySqls)}) {op} ({string.Join(", ", paramNames)}))";
        }

        var sb = new StringBuilder();
        sb.Append('(');
        for (int i = 0; i < clauses.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(" OR ");
            }

            string op = ComparisonOperator(clauses[i].Descending, direction);
            if (i == 0)
            {
                sb.Append('(').Append(keySqls[0]).Append(' ').Append(op).Append(' ').Append(paramNames[0]).Append(')');
            }
            else
            {
                sb.Append('(');
                for (int j = 0; j < i; j++)
                {
                    sb.Append('(').Append(keySqls[j]).Append(" = ").Append(paramNames[j]).Append(") AND ");
                }

                sb.Append('(').Append(keySqls[i]).Append(' ').Append(op).Append(' ').Append(paramNames[i]).Append(')');
                sb.Append(')');
            }
        }

        sb.Append(')');
        return sb.ToString();
    }

    private static string ComparisonOperator(bool descending, CelKeysetDirection direction)
    {
        bool useLessThan = direction == CelKeysetDirection.After ? descending : !descending;
        return useLessThan ? "<" : ">";
    }

    private static string TranslateKeyExpression(
        string expression,
        CelQueryValueKind fallbackKind,
        ICelQueryDialect dialect,
        CelEnv effectiveEnv,
        CelEnv? schemaEnv,
        string rootSource,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping)
    {
        ParseResult parsed = effectiveEnv.Parse(expression);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new CelQueryTranslationException($"CEL parse error in keyset order-by clause '{expression}': {string.Join("; ", parsed.Issues)}");
        }

        if (schemaEnv is not null && schemaEnv.Settings.Declarations.Count > 0)
        {
            var check = schemaEnv.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new CelQueryTranslationException($"CEL type check error in keyset order-by clause '{expression}': {string.Join("; ", check.Issues)}");
            }
        }

        policy?.Validate(parsed.Ast, stripRootVariable);

        CelQueryValueKind kind = ResolveAstKind(parsed.Ast, parsed.Ast.Expr);
        if (kind == CelQueryValueKind.Unknown)
        {
            kind = fallbackKind;
        }

        var segments = new List<string>();
        if (TryCollectFieldSegments(parsed.Ast.Expr, stripRootVariable, segments) && segments.Count > 0)
        {
            IReadOnlyList<string> mapped = mapping is not null ? mapping.Resolve(segments) : segments;
            return dialect.FormatFieldAccess(rootSource, mapped, kind);
        }

        throw new CelQueryTranslationException($"Keyset order-by clause '{expression}' must be a JSON field path.");
    }

    private static bool TryCollectFieldSegments(Expr expr, string? stripRootVariable, List<string> segments)
    {
        switch (expr)
        {
            case IdentExpr id:
                if (stripRootVariable is not null && string.Equals(id.Name, stripRootVariable, StringComparison.Ordinal))
                {
                    return true;
                }

                segments.Add(id.Name);
                return true;

            case SelectExpr { TestOnly: false } sel:
                if (!TryCollectFieldSegments(sel.Operand, stripRootVariable, segments))
                {
                    return false;
                }

                segments.Add(sel.Field);
                return true;

            case CallExpr { Function: "_[_]", Args.Count: 2 } idx when idx.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } key:
                if (!TryCollectFieldSegments(idx.Args[0], stripRootVariable, segments))
                {
                    return false;
                }

                segments.Add(key.Value.StringValue);
                return true;

            default:
                return false;
        }
    }

    private static CelQueryValueKind ResolveAstKind(CelAbstractSyntax ast, Expr expr)
    {
        if (ast.TypeMap is not null && ast.TypeMap.TryGetValue(expr.Id, out CelType? celType))
        {
            return celType.Kind switch
            {
                CelTypeKind.Bool => CelQueryValueKind.Boolean,
                CelTypeKind.Int or CelTypeKind.Uint => CelQueryValueKind.Integer,
                CelTypeKind.Double => CelQueryValueKind.Number,
                CelTypeKind.String => CelQueryValueKind.Text,
                _ => CelQueryValueKind.Unknown,
            };
        }

        return CelQueryValueKind.Unknown;
    }

    private static CelQueryValueKind InferValueKind(object value) => value switch
    {
        bool => CelQueryValueKind.Boolean,
        sbyte or byte or short or ushort or int or uint or long or ulong => CelQueryValueKind.Integer,
        float or double or decimal => CelQueryValueKind.Number,
        string or DateTime or DateTimeOffset or DateOnly or TimeOnly or Guid => CelQueryValueKind.Text,
        _ => CelQueryValueKind.Unknown,
    };

    private static object NormalizeParameterValue(object value) => value switch
    {
        sbyte or byte or short or ushort or int => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
        uint u => (long)u,
        float f => (double)f,
        decimal d => (double)d,
        DateTime dt => dt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        _ => value,
    };
}
