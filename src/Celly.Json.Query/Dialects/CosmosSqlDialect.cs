using System.Text;

namespace Celly.Json.Query;

/// <summary>
/// <see cref="ICelQueryDialect"/> for Azure Cosmos DB for NoSQL SQL queries.
/// </summary>
public sealed class CosmosSqlDialect : ICelQueryDialect
{
    /// <inheritdoc />
    public string Name => "CosmosDb";

    /// <inheritdoc />
    public string FormatParameterName(int index) => $"@p{index}";

    /// <inheritdoc />
    public string FormatBooleanLiteral(bool value) => value ? "true" : "false";

    /// <inheritdoc />
    public string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments)
        => FormatPath(sourceExpression, pathSegments);

    /// <inheritdoc />
    public string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind)
        => FormatPath(sourceExpression, pathSegments);

    /// <inheritdoc />
    public string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind) => iterAlias;

    /// <inheritdoc />
    public string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments)
        => $"IS_DEFINED({FormatPath(sourceExpression, pathSegments)})";

    /// <inheritdoc />
    public string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind)
        => $"ARRAY_CONTAINS({FormatPath(sourceExpression, arrayPath)}, {valueSql})";

    /// <inheritdoc />
    public string FormatStringStartsWith(string targetSql, string prefixParamSql)
        => $"STARTSWITH({targetSql}, {prefixParamSql})";

    /// <inheritdoc />
    public string FormatStringEndsWith(string targetSql, string suffixParamSql)
        => $"ENDSWITH({targetSql}, {suffixParamSql})";

    /// <inheritdoc />
    public string FormatStringContains(string targetSql, string substringParamSql)
        => $"CONTAINS({targetSql}, {substringParamSql})";

    /// <inheritdoc />
    public string FormatStringStartsWithIgnoreCase(string targetSql, string prefixParamSql)
        => $"STARTSWITH({targetSql}, {prefixParamSql}, true)";

    /// <inheritdoc />
    public string FormatStringEndsWithIgnoreCase(string targetSql, string suffixParamSql)
        => $"ENDSWITH({targetSql}, {suffixParamSql}, true)";

    /// <inheritdoc />
    public string FormatStringContainsIgnoreCase(string targetSql, string substringParamSql)
        => $"CONTAINS({targetSql}, {substringParamSql}, true)";

    /// <inheritdoc />
    public string? FormatStringMatches(string targetSql, string patternParamSql)
        => $"RegexMatch({targetSql}, {patternParamSql})";

    /// <inheritdoc />
    public string FormatSelectAlias(string columnAlias)
    {
        if (CelQueryDialects.IsSimpleIdentifier(columnAlias))
        {
            return columnAlias;
        }

        var sb = new StringBuilder(columnAlias.Length);
        for (int i = 0; i < columnAlias.Length; i++)
        {
            char ch = columnAlias[i];
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        }

        if (sb.Length == 0 || (!char.IsLetter(sb[0]) && sb[0] != '_'))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <inheritdoc />
    public string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind)
    {
        string path = FormatPath(sourceExpression, pathSegments);
        return targetKind == CelQueryValueKind.Text ? $"LENGTH({path})" : $"ARRAY_LENGTH({path})";
    }

    /// <inheritdoc />
    public string FormatConditional(string conditionSql, string thenSql, string elseSql)
        => $"({conditionSql} ? {thenSql} : {elseSql})";

    /// <inheritdoc />
    public string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
        => $"EXISTS(SELECT VALUE {iterAlias} FROM {iterAlias} IN {FormatPath(sourceExpression, arrayPath)} WHERE {predicateSql})";

    /// <inheritdoc />
    public string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
        => $"(NOT EXISTS(SELECT VALUE {iterAlias} FROM {iterAlias} IN {FormatPath(sourceExpression, arrayPath)} WHERE NOT ({predicateSql})))";

    private static string FormatPath(string source, IReadOnlyList<string> segments)
    {
        var sb = new StringBuilder(source);
        for (int i = 0; i < segments.Count; i++)
        {
            string seg = segments[i];
            if (CelQueryDialects.IsSimpleIdentifier(seg))
            {
                sb.Append('.').Append(seg);
            }
            else
            {
                sb.Append("[\"").Append(seg.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append("\"]");
            }
        }

        return sb.ToString();
    }
}
