namespace Celly.Json.Query;

/// <summary>
/// Pluggable SQL dialect for translating CEL AST nodes over JSON documents into database-specific SQL.
/// </summary>
public interface ICelQueryDialect
{
    /// <summary>
    /// Gets the human-readable dialect name (e.g., <c>"CosmosDb"</c>, <c>"PostgresJsonb"</c>).
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Formats a parameter placeholder for the given zero-based index (e.g., <c>"@p0"</c>).
    /// </summary>
    string FormatParameterName(int index);

    /// <summary>
    /// Formats a boolean literal expression (e.g., <c>"true"</c> or <c>"1"</c>).
    /// </summary>
    string FormatBooleanLiteral(bool value);

    /// <summary>
    /// Formats a boolean predicate expression (some dialects like SQL Server require <c>= 1</c> on bit expressions).
    /// </summary>
    string FormatBooleanFieldPredicate(string sourceExpression, IReadOnlyList<string> pathSegments);

    /// <summary>
    /// Formats a JSON field extraction from <paramref name="sourceExpression"/> along <paramref name="pathSegments"/>,
    /// applying an appropriate type cast when <paramref name="expectedKind"/> is known.
    /// </summary>
    string FormatFieldAccess(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind expectedKind);

    /// <summary>
    /// Formats a comprehension iterator variable reference (when iterating scalar array elements).
    /// </summary>
    string FormatScalarIterVar(string iterAlias, CelQueryValueKind expectedKind);

    /// <summary>
    /// Formats a field existence check (<c>has(a.b.c)</c>).
    /// </summary>
    string FormatHasField(string sourceExpression, IReadOnlyList<string> pathSegments);

    /// <summary>
    /// Formats an array containment check (<c>value in array</c>).
    /// </summary>
    string FormatArrayContains(string sourceExpression, IReadOnlyList<string> arrayPath, string valueSql, CelQueryValueKind valueKind);

    /// <summary>
    /// Formats a membership check against a single typed array parameter (e.g., PostgreSQL <c>= ANY(@p0)</c>).
    /// Returns <see langword="null"/> when the dialect does not support single-parameter array membership
    /// and should fall back to standard <c>IN (@p0, @p1, ...)</c>.
    /// </summary>
    string? FormatInArrayParameter(string leftSql, string arrayParamSql, CelQueryValueKind elementKind) => null;

    /// <summary>
    /// Optionally formats a field-to-constant equality predicate using a JSON containment operator
    /// (e.g., PostgreSQL <c>doc @&gt; CAST(@p0 AS jsonb)</c> for GIN <c>jsonb_path_ops</c> index usage).
    /// Returns <see langword="null"/> to fall back to standard <c>(field = @p0)</c>.
    /// </summary>
    string? FormatFieldEqualityContainment(string sourceExpression, IReadOnlyList<string> pathSegments, string jsonParamSql) => null;

    /// <summary>
    /// Optionally formats a constant-in-array membership predicate using a JSON containment operator
    /// (e.g., PostgreSQL <c>doc @&gt; CAST(@p0 AS jsonb)</c> where <c>@p0</c> is <c>{"roles":["admin"]}</c>).
    /// Returns <see langword="null"/> to fall back to <see cref="FormatArrayContains"/>.
    /// </summary>
    string? FormatArrayContainsContainment(string sourceExpression, IReadOnlyList<string> arrayPath, string jsonParamSql) => null;

    /// <summary>
    /// Formats a string <c>startsWith</c> check.
    /// </summary>
    string FormatStringStartsWith(string targetSql, string prefixParamSql);

    /// <summary>
    /// Formats a string <c>endsWith</c> check.
    /// </summary>
    string FormatStringEndsWith(string targetSql, string suffixParamSql);

    /// <summary>
    /// Formats a string <c>contains</c> check.
    /// </summary>
    string FormatStringContains(string targetSql, string substringParamSql);

    /// <summary>
    /// Formats a lowercase string conversion (used for CEL <c>lowerAscii()</c> / <c>toLower()</c>).
    /// </summary>
    string FormatStringLower(string targetSql) => $"LOWER({targetSql})";

    /// <summary>
    /// Formats a case-insensitive string <c>startsWith</c> check.
    /// </summary>
    string FormatStringStartsWithIgnoreCase(string targetSql, string prefixParamSql)
        => FormatStringStartsWith(FormatStringLower(targetSql), FormatStringLower(prefixParamSql));

    /// <summary>
    /// Formats a case-insensitive string <c>endsWith</c> check.
    /// </summary>
    string FormatStringEndsWithIgnoreCase(string targetSql, string suffixParamSql)
        => FormatStringEndsWith(FormatStringLower(targetSql), FormatStringLower(suffixParamSql));

    /// <summary>
    /// Formats a case-insensitive string <c>contains</c> check.
    /// </summary>
    string FormatStringContainsIgnoreCase(string targetSql, string substringParamSql)
        => FormatStringContains(FormatStringLower(targetSql), FormatStringLower(substringParamSql));

    /// <summary>
    /// Optionally formats a CEL <c>matches(pattern)</c> regular-expression check.
    /// Returns <see langword="null"/> when the dialect does not natively support regular-expression matching.
    /// </summary>
    string? FormatStringMatches(string targetSql, string patternParamSql) => null;

    /// <summary>
    /// Formats a column alias identifier for <c>SELECT</c> projection lists.
    /// </summary>
    string FormatSelectAlias(string columnAlias) => $"\"{columnAlias.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    /// <summary>
    /// Gets whether this dialect supports SQL row-value tuple comparisons such as <c>(a, b) &lt; (@p0, @p1)</c>
    /// for multi-column keyset pagination when all ordering clauses share the same direction.
    /// </summary>
    bool SupportsRowValueComparison => false;

    /// <summary>
    /// Formats <c>size(x)</c> for strings or arrays.
    /// </summary>
    string FormatSize(string sourceExpression, IReadOnlyList<string> pathSegments, CelQueryValueKind targetKind);

    /// <summary>
    /// Formats a conditional ternary expression (<c>cond ? thenExpr : elseExpr</c>).
    /// </summary>
    string FormatConditional(string conditionSql, string thenSql, string elseSql);

    /// <summary>
    /// Formats an <c>exists(iterVar, predicate)</c> comprehension over a JSON array.
    /// </summary>
    string FormatExistsComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql);

    /// <summary>
    /// Formats an <c>all(iterVar, predicate)</c> comprehension over a JSON array.
    /// </summary>
    string FormatAllComprehension(string sourceExpression, IReadOnlyList<string> arrayPath, string iterAlias, string predicateSql);
}
