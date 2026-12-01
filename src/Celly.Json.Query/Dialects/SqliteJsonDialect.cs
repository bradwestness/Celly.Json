namespace Celly.Json.Query;

/// <summary>
/// <see cref="ICelQueryDialect"/> for SQLite JSON1 (<c>json_extract</c>, <c>json_type</c>, <c>json_each</c>).
/// </summary>
public sealed class SqliteJsonDialect : ICelQueryDialect
{
    /// <inheritdoc />
    public string Name => "Sqlite";

    /// <inheritdoc />
    public bool SupportsRowValueComparison => true;

    /// <inheritdoc />
    public string FormatParameterName(int index) => $"@p{index}";

    /// <inheritdoc />
    public string FormatBooleanLiteral(bool value) => value ? "1" : "0";

    /// <inheritdoc />
    public string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments)
        => $"({FormatExtract(sourceExpression, pathSegments)} = 1)";

    /// <inheritdoc />
    public string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind)
        => FormatExtract(sourceExpression, pathSegments);

    /// <inheritdoc />
    public string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind) => $"{iterAlias}.value";

    /// <inheritdoc />
    public string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"(json_type({jsonSource}, '{path}') IS NOT NULL)";
    }

    /// <inheritdoc />
    public string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"EXISTS (SELECT 1 FROM json_each({jsonSource}, '{path}') WHERE value = {valueSql})";
    }

    /// <inheritdoc />
    public string FormatStringStartsWith(string targetSql, string prefixParamSql)
        => $"(substr({targetSql}, 1, length({prefixParamSql})) = {prefixParamSql})";

    /// <inheritdoc />
    public string FormatStringEndsWith(string targetSql, string suffixParamSql)
        => $"(length({targetSql}) >= length({suffixParamSql}) AND substr({targetSql}, length({targetSql}) - length({suffixParamSql}) + 1) = {suffixParamSql})";

    /// <inheritdoc />
    public string FormatStringContains(string targetSql, string substringParamSql)
        => $"(instr({targetSql}, {substringParamSql}) > 0)";

    /// <inheritdoc />
    public string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return targetKind == CelQueryValueKind.Text
            ? $"length(json_extract({jsonSource}, '{path}'))"
            : $"json_array_length({jsonSource}, '{path}')";
    }

    /// <inheritdoc />
    public string FormatConditional(string conditionSql, string thenSql, string elseSql)
        => $"(CASE WHEN {conditionSql} THEN {thenSql} ELSE {elseSql} END)";

    /// <inheritdoc />
    public string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"EXISTS (SELECT 1 FROM json_each({jsonSource}, '{path}') AS {iterAlias} WHERE {predicateSql})";
    }

    /// <inheritdoc />
    public string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(arrayPath));
        return $"(NOT EXISTS (SELECT 1 FROM json_each({jsonSource}, '{path}') AS {iterAlias} WHERE NOT ({predicateSql})))";
    }

    private static string FormatExtract(string sourceExpression, IReadOnlyList<string> pathSegments)
    {
        string jsonSource = ResolveSource(sourceExpression);
        string path = CelQueryDialects.EscapeSqlSingleQuoted(CelQueryDialects.BuildJsonPath(pathSegments));
        return $"json_extract({jsonSource}, '{path}')";
    }

    private static string ResolveSource(string sourceExpression)
        => sourceExpression.StartsWith("_e", StringComparison.Ordinal) ? $"{sourceExpression}.value" : sourceExpression;
}
