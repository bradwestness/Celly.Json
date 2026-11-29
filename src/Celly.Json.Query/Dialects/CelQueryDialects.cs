using System.Text;

namespace Celly.Json.Query;

/// <summary>
/// Built-in <see cref="ICelQueryDialect"/> instances for common JSON-capable databases.
/// </summary>
public static class CelQueryDialects
{
    /// <summary>Azure Cosmos DB for NoSQL dialect.</summary>
    public static ICelQueryDialect Cosmos { get; } = new CosmosSqlDialect();

    /// <summary>PostgreSQL <c>jsonb</c> dialect.</summary>
    public static ICelQueryDialect PostgresJsonb { get; } = new PostgresJsonbDialect();

    /// <summary>SQL Server 2022+ JSON column (<c>JSON</c> / <c>NVARCHAR(MAX)</c>) dialect.</summary>
    public static ICelQueryDialect SqlServer { get; } = new SqlServerJsonDialect();

    /// <summary>SQLite JSON1 (<c>json_extract</c> / <c>json_each</c>) dialect.</summary>
    public static ICelQueryDialect Sqlite { get; } = new SqliteJsonDialect();

    internal static string BuildJsonPath(IReadOnlyList<string> segments)
    {
        var sb = new StringBuilder("$");
        for (int i = 0; i < segments.Count; i++)
        {
            string seg = segments[i];
            if (IsSimpleIdentifier(seg))
            {
                sb.Append('.').Append(seg);
            }
            else
            {
                sb.Append(".\"").Append(seg.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
            }
        }

        return sb.ToString();
    }

    internal static bool IsSimpleIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return false;
        }

        if (!(char.IsLetter(s[0]) || s[0] == '_'))
        {
            return false;
        }

        for (int i = 1; i < s.Length; i++)
        {
            if (!(char.IsLetterOrDigit(s[i]) || s[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }

    internal static string EscapeSqlSingleQuoted(string s) => s.Replace("'", "''", StringComparison.Ordinal);
}
