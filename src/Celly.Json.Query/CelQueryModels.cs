using System.Diagnostics.CodeAnalysis;

namespace Celly.Json.Query;

/// <summary>
/// A named parameter extracted during CEL-to-database query translation.
/// All literal values are parameterized to prevent SQL/query injection.
/// </summary>
public sealed record CelQueryParameter(string Name, object? Value);

/// <summary>
/// A parameterized SQL predicate produced by <see cref="CelSqlQueryTranslator"/>.
/// </summary>
public sealed class CelSqlQuery
{
    /// <summary>
    /// Creates a new <see cref="CelSqlQuery"/>.
    /// </summary>
    public CelSqlQuery(string whereClause, IReadOnlyList<CelQueryParameter> parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(whereClause);
        ArgumentNullException.ThrowIfNull(parameters);
        WhereClause = whereClause;
        Parameters = parameters;
    }

    /// <summary>
    /// Gets the parameterized SQL <c>WHERE</c> predicate (without the leading <c>WHERE</c> keyword).
    /// </summary>
    public string WhereClause { get; }

    /// <summary>
    /// Gets the ordered list of parameters referenced by <see cref="WhereClause"/>.
    /// </summary>
    public IReadOnlyList<CelQueryParameter> Parameters { get; }

    /// <summary>
    /// Formats a full <c>SELECT</c> statement using <see cref="WhereClause"/>.
    /// </summary>
    public string ToSelectSql(string fromClause, string selectList = "*")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromClause);
        ArgumentException.ThrowIfNullOrWhiteSpace(selectList);
        return $"SELECT {selectList} FROM {fromClause} WHERE {WhereClause}";
    }

    /// <summary>
    /// Formats a full <c>SELECT</c> statement using <see cref="WhereClause"/> and an optional <c>ORDER BY</c> clause.
    /// </summary>
    public string ToSelectSql(string fromClause, string selectList, string? orderByClause)
    {
        string sql = ToSelectSql(fromClause, selectList);
        return string.IsNullOrWhiteSpace(orderByClause) ? sql : $"{sql} ORDER BY {orderByClause}";
    }

    /// <summary>
    /// Combines this predicate with <paramref name="other"/> using logical <c>AND</c>, merging both parameter lists.
    /// Parameter names must be distinct (pass <c>parameterStartIndex: filter.Parameters.Count</c> to
    /// <see cref="CelSqlQueryTranslator.TranslateKeyset"/> to avoid collisions).
    /// </summary>
    public CelSqlQuery CombineAnd(CelSqlQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);

        var merged = new List<CelQueryParameter>(Parameters.Count + other.Parameters.Count);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (CelQueryParameter p in Parameters)
        {
            seenNames.Add(p.Name);
            merged.Add(p);
        }

        foreach (CelQueryParameter p in other.Parameters)
        {
            if (!seenNames.Add(p.Name))
            {
                throw new ArgumentException(
                    $"Duplicate SQL parameter name '{p.Name}' when combining queries. Pass parameterStartIndex to avoid collisions.",
                    nameof(other));
            }

            merged.Add(p);
        }

        return new CelSqlQuery($"({WhereClause}) AND ({other.WhereClause})", merged);
    }
}

/// <summary>
/// Exception thrown when a CEL expression cannot be translated to the target database query language.
/// </summary>
public sealed class CelQueryTranslationException : InvalidOperationException
{
    /// <summary>
    /// Creates a new <see cref="CelQueryTranslationException"/>.
    /// </summary>
    public CelQueryTranslationException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates a new <see cref="CelQueryTranslationException"/> with an inner exception.
    /// </summary>
    public CelQueryTranslationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Inferred or schema-checked value kind used by SQL dialects to emit exact casts and built-in functions.
/// </summary>
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Represents JSON/CEL value kinds.")]
public enum CelQueryValueKind
{
    /// <summary>Dynamic or unknown type.</summary>
    Unknown = 0,

    /// <summary>JSON null.</summary>
    Null = 1,

    /// <summary>Boolean value.</summary>
    Boolean = 2,

    /// <summary>64-bit signed integer.</summary>
    Integer = 3,

    /// <summary>IEEE-754 double-precision floating-point number.</summary>
    Number = 4,

    /// <summary>UTF-8 string.</summary>
    Text = 5,

    /// <summary>JSON array / CEL list.</summary>
    Array = 6,

    /// <summary>JSON object / CEL map or struct.</summary>
    Map = 7,
}
