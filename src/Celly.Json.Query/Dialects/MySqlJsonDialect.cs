namespace Celly.Json.Query;

/// <summary>
/// <see cref="ICelQueryDialect"/> for MySQL 8+ and MariaDB JSON columns
/// (<c>-&gt;&gt;</c>, <c>JSON_CONTAINS</c>, <c>JSON_CONTAINS_PATH</c>, <c>JSON_LENGTH</c>, <c>JSON_TABLE</c>).
/// </summary>
public sealed class MySqlJsonDialect : ICelQueryDialect
{
    /// <inheritdoc />
    public string Name => "MySql";

    /// <inheritdoc />
    public bool SupportsRowValueComparison => true;

    /// <inheritdoc />
    public string FormatParameterName(int index) => $"@p{index}";

    /// <inheritdoc />
    public string FormatBooleanLiteral(bool value) => value ? "TRUE" : "FALSE";

    /// <inheritdoc />
    public string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments)
        => $"({FormatUnquotedExtract(sourceExpression, pathSegments)} = 'true')";

    /// <inheritdoc />
    public string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind)
    {
        if (expectedKind is CelQueryValueKind.Array or CelQueryValueKind.Map)
        {
            string jsonSource = ResolveSource(sourceExpression);
            string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
            return $"JSON_EXTRACT({jsonSource}, '{path}')";
        }

        string text = FormatUnquotedExtract(sourceExpression, pathSegments);
        return CastText(text, expectedKind);
    }

    /// <inheritdoc />
    public string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind)
    {
        string text = $"JSON_UNQUOTE({iterAlias}.val)";
        return CastText(text, expectedKind);
    }

    /// <inheritdoc />
    public string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"(JSON_CONTAINS_PATH({jsonSource}, 'one', '{path}') = 1)";
    }

    /// <inheritdoc />
    public string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"(JSON_CONTAINS({jsonSource}, JSON_ARRAY({valueSql}), '{path}') = 1)";
    }

    /// <inheritdoc />
    public string FormatStringStartsWith(string targetSql, string prefixParamSql)
        => $"(LEFT({targetSql}, CHAR_LENGTH({prefixParamSql})) = {prefixParamSql})";

    /// <inheritdoc />
    public string FormatStringEndsWith(string targetSql, string suffixParamSql)
        => $"(RIGHT({targetSql}, CHAR_LENGTH({suffixParamSql})) = {suffixParamSql})";

    /// <inheritdoc />
    public string FormatStringContains(string targetSql, string substringParamSql)
        => $"(LOCATE({substringParamSql}, {targetSql}) > 0)";

    /// <inheritdoc />
    public string? FormatStringMatches(string targetSql, string patternParamSql)
        => $"REGEXP_LIKE({targetSql}, {patternParamSql})";

    /// <inheritdoc />
    public string FormatSelectAlias(string columnAlias)
        => $"`{columnAlias.Replace("`", "``", StringComparison.Ordinal)}`";

    /// <inheritdoc />
    public string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind)
    {
        if (targetKind == CelQueryValueKind.Text)
        {
            return $"CHAR_LENGTH({FormatUnquotedExtract(sourceExpression, pathSegments)})";
        }

        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"JSON_LENGTH({jsonSource}, '{path}')";
    }

    /// <inheritdoc />
    public string FormatConditional(string conditionSql, string thenSql, string elseSql)
        => $"(CASE WHEN {conditionSql} THEN {thenSql} ELSE {elseSql} END)";

    /// <inheritdoc />
    public string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"EXISTS (SELECT 1 FROM JSON_TABLE({jsonSource}, '{path}[*]' COLUMNS (val JSON PATH '$')) AS {iterAlias} WHERE {predicateSql})";
    }

    /// <inheritdoc />
    public string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"(NOT EXISTS (SELECT 1 FROM JSON_TABLE({jsonSource}, '{path}[*]' COLUMNS (val JSON PATH '$')) AS {iterAlias} WHERE NOT ({predicateSql})))";
    }

    private static string FormatUnquotedExtract(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"({jsonSource} ->> '{path}')";
    }

    private static string CastText(string textExpr, CelQueryValueKind kind) => kind switch
    {
        CelQueryValueKind.Integer => $"CAST({textExpr} AS SIGNED)",
        CelQueryValueKind.Number => $"CAST({textExpr} AS DOUBLE)",
        CelQueryValueKind.Boolean => $"({textExpr} = 'true')",
        _ => textExpr,
    };

    private static string ResolveSource(string sourceExpression)
        => sourceExpression.StartsWith("_e", StringComparison.Ordinal) ? $"{sourceExpression}.val" : sourceExpression;
}
