namespace Celly.Json.Query;

/// <summary>
/// <see cref="ICelQueryDialect"/> for SQL Server 2022+ JSON columns (<c>JSON</c> / <c>NVARCHAR(MAX)</c>).
/// </summary>
public sealed class SqlServerJsonDialect : ICelQueryDialect
{
    /// <inheritdoc />
    public string Name => "SqlServer";

    /// <inheritdoc />
    public string FormatParameterName(int index) => $"@p{index}";

    /// <inheritdoc />
    public string FormatBooleanLiteral(bool value) => value ? "(1 = 1)" : "(1 = 0)";

    /// <inheritdoc />
    public string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"(JSON_VALUE({jsonSource}, '{path}') = 'true')";
    }

    /// <inheritdoc />
    public string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        string raw = $"JSON_VALUE({jsonSource}, '{path}')";

        return expectedKind switch
        {
            CelQueryValueKind.Integer => $"CAST({raw} AS BIGINT)",
            CelQueryValueKind.Number => $"CAST({raw} AS FLOAT)",
            CelQueryValueKind.Boolean => $"CASE WHEN {raw} = 'true' THEN 1 WHEN {raw} = 'false' THEN 0 ELSE NULL END",
            _ => raw,
        };
    }

    /// <inheritdoc />
    public string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind)
    {
        string raw = $"{iterAlias}.[value]";
        return expectedKind switch
        {
            CelQueryValueKind.Integer => $"CAST({raw} AS BIGINT)",
            CelQueryValueKind.Number => $"CAST({raw} AS FLOAT)",
            CelQueryValueKind.Boolean => $"CASE WHEN {raw} = 'true' THEN 1 WHEN {raw} = 'false' THEN 0 ELSE NULL END",
            _ => raw,
        };
    }

    /// <inheritdoc />
    public string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"(JSON_PATH_EXISTS({jsonSource}, '{path}') = 1)";
    }

    /// <inheritdoc />
    public string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        string elemSql = valueKind switch
        {
            CelQueryValueKind.Integer => "CAST([value] AS BIGINT)",
            CelQueryValueKind.Number => "CAST([value] AS FLOAT)",
            _ => "[value]",
        };
        return $"EXISTS (SELECT 1 FROM OPENJSON({jsonSource}, '{path}') WHERE {elemSql} = {valueSql})";
    }

    /// <inheritdoc />
    public string FormatStringStartsWith(string targetSql, string prefixParamSql)
        => $"(LEFT({targetSql}, LEN({prefixParamSql})) = {prefixParamSql})";

    /// <inheritdoc />
    public string FormatStringEndsWith(string targetSql, string suffixParamSql)
        => $"(RIGHT({targetSql}, LEN({suffixParamSql})) = {suffixParamSql})";

    /// <inheritdoc />
    public string FormatStringContains(string targetSql, string substringParamSql)
        => $"(CHARINDEX({substringParamSql}, {targetSql}) > 0)";

    /// <inheritdoc />
    public string FormatSelectAlias(string columnAlias)
        => $"[{columnAlias.Replace("]", "]]", StringComparison.Ordinal)}]";

    /// <inheritdoc />
    public string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return targetKind == CelQueryValueKind.Text
            ? $"LEN(JSON_VALUE({jsonSource}, '{path}'))"
            : $"(SELECT COUNT(*) FROM OPENJSON({jsonSource}, '{path}'))";
    }

    /// <inheritdoc />
    public string FormatConditional(string conditionSql, string thenSql, string elseSql)
        => $"(CASE WHEN {conditionSql} THEN {thenSql} ELSE {elseSql} END)";

    /// <inheritdoc />
    public string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"EXISTS (SELECT 1 FROM OPENJSON({jsonSource}, '{path}') AS {iterAlias} WHERE {predicateSql})";
    }

    /// <inheritdoc />
    public string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"(NOT EXISTS (SELECT 1 FROM OPENJSON({jsonSource}, '{path}') AS {iterAlias} WHERE NOT ({predicateSql})))";
    }

    private static string ResolveSource(string sourceExpression)
        => sourceExpression.StartsWith("_e", StringComparison.Ordinal) ? $"{sourceExpression}.[value]" : sourceExpression;
}
