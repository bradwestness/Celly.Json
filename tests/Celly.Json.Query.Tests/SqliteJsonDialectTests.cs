using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Celly.Json.Query.Tests;

public sealed class SqliteJsonDialectTests : IDisposable
{
    private static readonly ImmutableArray<(string Id, string Json)> SeedDocs =
    [
        ("1", """{"user":{"name":"Alice","age":32,"active":true,"email":"alice@example.com","roles":["admin","editor"]},"tier":"enterprise","score":95.5,"items":[{"sku":"A1","price":25,"qty":2},{"sku":"B2","price":60,"qty":1}]}"""),
        ("2", """{"user":{"name":"Bob","age":17,"active":true,"roles":["viewer"]},"tier":"free","score":40.0,"items":[{"sku":"C3","price":10,"qty":5}]}"""),
        ("3", """{"user":{"name":"Charlie","age":45,"active":false,"email":"charlie@example.com","roles":["editor"]},"tier":"pro","score":82.0,"items":[{"sku":"D4","price":120,"qty":0},{"sku":"E5","price":55,"qty":2}]}"""),
        ("4", """{"user":{"name":"Diana","age":28,"active":true,"roles":["admin"]},"tier":"pro","score":88.5,"items":[{"sku":"F6","price":30,"qty":3}]}"""),
    ];

    private readonly SqliteConnection _conn;

    public SqliteJsonDialectTests()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open();

        using SqliteCommand create = _conn.CreateCommand();
        create.CommandText = "CREATE TABLE docs (id TEXT PRIMARY KEY, doc TEXT NOT NULL);";
        create.ExecuteNonQuery();

        foreach ((string id, string json) in SeedDocs)
        {
            using SqliteCommand ins = _conn.CreateCommand();
            ins.CommandText = "INSERT INTO docs (id, doc) VALUES (@id, @doc);";
            ins.Parameters.AddWithValue("@id", id);
            ins.Parameters.AddWithValue("@doc", json);
            ins.ExecuteNonQuery();
        }
    }

    public void Dispose() => _conn.Dispose();

    [Theory]
    [InlineData("user.age >= 18 && user.active")]
    [InlineData("'admin' in user.roles")]
    [InlineData("has(user.email)")]
    [InlineData("!has(user.email)")]
    [InlineData("tier in ['pro', 'enterprise']")]
    [InlineData("user.name.startsWith('Al') || user.name.endsWith('na')")]
    [InlineData("user.name.contains('ar')")]
    [InlineData("size(user.roles) == 2")]
    [InlineData("score > 85.0")]
    [InlineData("items.exists(i, i.price >= 50 && i.qty > 0)")]
    [InlineData("items.all(i, i.qty > 0)")]
    public void LiveSqliteQuery_MatchesInMemoryCellyOracle(string celExpression)
    {
        // 1. In-memory Celly.Json oracle
        CelProgram oracle = CelEnv.Default.Compile(celExpression);
        List<string> expectedIds = [];
        foreach ((string id, string json) in SeedDocs)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (oracle.EvalJsonBool(doc))
            {
                expectedIds.Add(id);
            }
        }

        // 2. Live SQLite execution via Celly.Json.Query
        CelSqlQuery query = CelSqlQueryTranslator.Translate(celExpression, CelQueryDialects.Sqlite, rootSource: "doc");
        using SqliteCommand cmd = _conn.CreateCommand();
        cmd.CommandText = query.ToSelectSql("docs", "id") + " ORDER BY id";
        foreach (CelQueryParameter p in query.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
        }

        List<string> actualIds = [];
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            actualIds.Add(reader.GetString(0));
        }

        Assert.Equal(expectedIds, actualIds);
    }

    [Fact]
    public void LiveSqliteQuery_TranslateOrderBy_SortsResultsCorrectly()
    {
        CelSqlQuery query = CelSqlQueryTranslator.Translate("user.active", CelQueryDialects.Sqlite, rootSource: "doc");
        string orderBy = CelSqlQueryTranslator.TranslateOrderBy("tier asc, user.age desc", CelQueryDialects.Sqlite, rootSource: "doc");

        using SqliteCommand cmd = _conn.CreateCommand();
        cmd.CommandText = query.ToSelectSql("docs", "id", orderBy);
        foreach (CelQueryParameter p in query.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
        }

        List<string> actualIds = [];
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            actualIds.Add(reader.GetString(0));
        }

        // Active docs: 1 (enterprise, 32), 2 (free, 17), 4 (pro, 28) -> ordered by tier ASC: 1, 2, 4
        Assert.Equal(["1", "2", "4"], actualIds);

        // Null/empty orderByClause in ToSelectSql omits ORDER BY
        Assert.DoesNotContain("ORDER BY", query.ToSelectSql("docs", "id", null), StringComparison.Ordinal);
    }
}
