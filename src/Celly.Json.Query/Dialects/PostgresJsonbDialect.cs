using System.Text;

namespace Celly.Json.Query;

/// <summary>
/// <see cref="ICelQueryDialect"/> for PostgreSQL <c>jsonb</c> columns.
/// </summary>
public sealed class PostgresJsonbDialect : ICelQueryDialect
{
    /// <summary>
    /// Creates a new <see cref="PostgresJsonbDialect"/>.
    /// </summary>
    /// <param name="useGinContainment">
    /// When <see langword="true"/>, emits GIN-indexable <c>@&gt; CAST(@pN AS jsonb)</c> containment predicates
    /// for constant field equality and constant-in-array checks (ideal for <c>jsonb_path_ops</c> GIN indexes).
    /// </param>
    public PostgresJsonbDialect(bool useGinContainment = false)
    {
        UseGinContainment = useGinContainment;
    }

    /// <summary>
    /// Gets whether GIN-indexable <c>@&gt;</c> containment predicates are emitted for constant equality and array membership.
    /// </summary>
    public bool UseGinContainment { get; }

    /// <inheritdoc />
    public string Name => UseGinContainment ? "PostgresJsonbGin" : "PostgresJsonb";

    /// <inheritdoc />
    public bool SupportsRowValueComparison => true;

    /// <inheritdoc />
    public string FormatParameterName(int index) => $"@p{index}";

    /// <inheritdoc />
    public string FormatBooleanLiteral(bool value) => value ? "TRUE" : "FALSE";

    /// <inheritdoc />
    public string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments)
        => $"({FormatTextExtract(sourceExpression, pathSegments)}::boolean)";

    /// <inheritdoc />
    public string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind)
    {
        string text = FormatTextExtract(sourceExpression, pathSegments);
        return CastText(text, expectedKind);
    }

    /// <inheritdoc />
    public string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind)
    {
        string text = $"({iterAlias} #>> '{{}}')";
        return CastText(text, expectedKind);
    }

    /// <inheritdoc />
    public string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string key = CelQueryDialects.EscapeSqlSingleQuoted(pathSegments[^1]);
        if (pathSegments.Count == 1)
        {
            return $"({sourceExpression} ? '{key}')";
        }

        string parentPath = FormatPgPathArray(pathSegments, pathSegments.Count - 1);
        return $"(({sourceExpression} #> '{parentPath}') ? '{key}')";
    }

    /// <inheritdoc />
    public string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind)
    {
        string pgPath = FormatPgPathArray(arrayPath, arrayPath.Count);
        string elemSql = CastText("(_arr #>> '{}')", valueKind);
        return $"EXISTS (SELECT 1 FROM jsonb_array_elements({sourceExpression} #> '{pgPath}') AS _arr WHERE {elemSql} = {valueSql})";
    }

    /// <inheritdoc />
    public string? FormatInArrayParameter(string leftSql, string arrayParamSql, CelQueryValueKind elementKind)
        => $"({leftSql} = ANY({arrayParamSql}))";

    /// <inheritdoc />
    public string? FormatFieldEqualityContainment(string sourceExpression, IReadOnlyList<string> pathSegments, string jsonParamSql)
        => UseGinContainment ? $"({sourceExpression} @> CAST({jsonParamSql} AS jsonb))" : null;

    /// <inheritdoc />
    public string? FormatArrayContainsContainment(string sourceExpression, IReadOnlyList<string> arrayPath, string jsonParamSql)
        => UseGinContainment ? $"({sourceExpression} @> CAST({jsonParamSql} AS jsonb))" : null;

    /// <inheritdoc />
    public string FormatStringStartsWith(string targetSql, string prefixParamSql)
        => $"starts_with({targetSql}, {prefixParamSql})";

    /// <inheritdoc />
    public string FormatStringEndsWith(string targetSql, string suffixParamSql)
        => $"(right({targetSql}, length({suffixParamSql})) = {suffixParamSql})";

    /// <inheritdoc />
    public string FormatStringContains(string targetSql, string substringParamSql)
        => $"(strpos({targetSql}, {substringParamSql}) > 0)";

    /// <inheritdoc />
    public string FormatStringStartsWithIgnoreCase(string targetSql, string prefixParamSql)
        => $"({targetSql} ILIKE ({EscapeLikeParam(prefixParamSql)} || '%') ESCAPE '\\')";

    /// <inheritdoc />
    public string FormatStringEndsWithIgnoreCase(string targetSql, string suffixParamSql)
        => $"({targetSql} ILIKE ('%' || {EscapeLikeParam(suffixParamSql)}) ESCAPE '\\')";

    /// <inheritdoc />
    public string FormatStringContainsIgnoreCase(string targetSql, string substringParamSql)
        => $"({targetSql} ILIKE ('%' || {EscapeLikeParam(substringParamSql)} || '%') ESCAPE '\\')";

    /// <inheritdoc />
    public string? FormatStringMatches(string targetSql, string patternParamSql)
        => $"({targetSql} ~ {patternParamSql})";

    private static string EscapeLikeParam(string paramSql)
        => $"replace(replace(replace({paramSql}, '\\', '\\\\'), '%', '\\%'), '_', '\\_')";

    /// <inheritdoc />
    public string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind)
    {
        if (targetKind == CelQueryValueKind.Text)
        {
            return $"length({FormatTextExtract(sourceExpression, pathSegments)})";
        }

        string pgPath = FormatPgPathArray(pathSegments, pathSegments.Count);
        return $"jsonb_array_length({sourceExpression} #> '{pgPath}')";
    }

    /// <inheritdoc />
    public string FormatConditional(string conditionSql, string thenSql, string elseSql)
        => $"(CASE WHEN {conditionSql} THEN {thenSql} ELSE {elseSql} END)";

    /// <inheritdoc />
    public string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string pgPath = FormatPgPathArray(arrayPath, arrayPath.Count);
        return $"EXISTS (SELECT 1 FROM jsonb_array_elements({sourceExpression} #> '{pgPath}') AS {iterAlias} WHERE {predicateSql})";
    }

    /// <inheritdoc />
    public string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string pgPath = FormatPgPathArray(arrayPath, arrayPath.Count);
        return $"(NOT EXISTS (SELECT 1 FROM jsonb_array_elements({sourceExpression} #> '{pgPath}') AS {iterAlias} WHERE NOT ({predicateSql})))";
    }

    private static string FormatTextExtract(string source, IReadOnlyList<string> segments)
    {
        string pgPath = FormatPgPathArray(segments, segments.Count);
        return $"({source} #>> '{pgPath}')";
    }

    private static string CastText(string textExpr, CelQueryValueKind kind) => kind switch
    {
        CelQueryValueKind.Integer => $"({textExpr}::bigint)",
        CelQueryValueKind.Number => $"({textExpr}::double precision)",
        CelQueryValueKind.Boolean => $"({textExpr}::boolean)",
        _ => textExpr,
    };

    private static string FormatPgPathArray(IReadOnlyList<string> segments, int count)
    {
        var sb = new StringBuilder("{");
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            string seg = segments[i]
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal);
            sb.Append('"').Append(CelQueryDialects.EscapeSqlSingleQuoted(seg)).Append('"');
        }

        sb.Append('}');
        return sb.ToString();
    }
}
