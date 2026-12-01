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

    /// <summary>
    /// PostgreSQL <c>jsonb</c> dialect with GIN <c>@&gt;</c> containment optimization enabled
    /// (ideal for <c>USING GIN (doc jsonb_path_ops)</c> indexes).
    /// </summary>
    public static ICelQueryDialect PostgresJsonbGin { get; } = new PostgresJsonbDialect(useGinContainment: true);

    /// <summary>SQL Server 2022+ JSON column (<c>JSON</c> / <c>NVARCHAR(MAX)</c>) dialect.</summary>
    public static ICelQueryDialect SqlServer { get; } = new SqlServerJsonDialect();

    /// <summary>SQLite JSON1 (<c>json_extract</c> / <c>json_each</c>) dialect.</summary>
    public static ICelQueryDialect Sqlite { get; } = new SqliteJsonDialect();

    /// <summary>MySQL 8+ / MariaDB JSON (<c>-&gt;&gt;</c> / <c>JSON_CONTAINS</c> / <c>JSON_LENGTH</c>) dialect.</summary>
    public static ICelQueryDialect MySql { get; } = new MySqlJsonDialect();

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
