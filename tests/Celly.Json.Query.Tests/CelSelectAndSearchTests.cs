using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Celly.Json.Query.Tests;

public sealed class CelSelectAndSearchTests
{
    private const string SchemaJson = """
        {
          "type": "object",
          "properties": {
            "id": { "type": "integer" },
            "user": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "age": { "type": "integer" },
                "active": { "type": "boolean" }
              }
            }
          }
        }
        """;

    [Fact]
    public void TranslateSelect_GeneratesDialectSpecificProjectionLists()
    {
        CelEnv env = JsonSchemaEnv.Create(SchemaJson);

        string pg = CelSqlQueryTranslator.TranslateSelect("id, user.name, user.age as age", CelQueryDialects.PostgresJsonb, env, rootSource: "doc", cache: CelQueryCache.Disabled);
        Assert.Equal("((doc #>> '{\"id\"}')::bigint) AS \"id\", (doc #>> '{\"user\",\"name\"}') AS \"user_name\", ((doc #>> '{\"user\",\"age\"}')::bigint) AS \"age\"", pg);

        string cosmos = CelSqlQueryTranslator.TranslateSelect("id, user.name as full-name", CelQueryDialects.Cosmos, env, rootSource: "c", cache: CelQueryCache.Disabled);
        Assert.Equal("c.id AS id, c.user.name AS full_name", cosmos);

        string sqlServer = CelSqlQueryTranslator.TranslateSelect("id, user.name as userName", CelQueryDialects.SqlServer, env, rootSource: "doc", cache: CelQueryCache.Disabled);
        Assert.Equal("CAST(JSON_VALUE(doc, '$.id') AS BIGINT) AS [id], JSON_VALUE(doc, '$.user.name') AS [userName]", sqlServer);

        string sqlite = CelSqlQueryTranslator.TranslateSelect("id, user.name", CelQueryDialects.Sqlite, env, rootSource: "doc", cache: CelQueryCache.Disabled);
        Assert.Equal("json_extract(doc, '$.id') AS \"id\", json_extract(doc, '$.user.name') AS \"user_name\"", sqlite);
    }

    [Fact]
    public void TranslateSelect_RespectsPolicyMappingStripRootAndCache()
    {
        var policy = new CelQueryPolicy
        {
            AllowedFields = new HashSet<string>(StringComparer.Ordinal) { "id", "user.name" },
            DeniedFields = new HashSet<string>(StringComparer.Ordinal) { "user.secret" },
        };
        CelFieldMapping mapping = new CelFieldMapping()
            .Map("user.name", "profile.display_name");
        var cache = new CelQueryCache(16);

        string s1 = CelSqlQueryTranslator.TranslateSelect(
            "order.id, order.user.name",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            stripRootVariable: "order",
            policy: policy,
            mapping: mapping,
            cache: cache);
        string s2 = CelSqlQueryTranslator.TranslateSelect(
            "order.id, order.user.name",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            stripRootVariable: "order",
            policy: policy,
            mapping: mapping,
            cache: cache);

        Assert.Equal(s1, s2);
        Assert.Contains("profile", s1, StringComparison.Ordinal);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(1, cache.Hits);

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateSelect("user.secret", CelQueryDialects.PostgresJsonb, policy: policy, cache: CelQueryCache.Disabled));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateSelect("id, ", CelQueryDialects.PostgresJsonb, cache: CelQueryCache.Disabled));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateSelect("1 + 2", CelQueryDialects.PostgresJsonb, cache: CelQueryCache.Disabled));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateSelect("id as ", CelQueryDialects.PostgresJsonb, cache: CelQueryCache.Disabled));
    }

    [Fact]
    public void TranslateSql_SupportsCaseInsensitiveSearchLowerAndMatches()
    {
        CelSqlQuery pg = CelSqlQueryTranslator.Translate(
            "user.name.containsIgnoreCase('ali') && user.name.startsWithIgnoreCase('al') && user.name.endsWithIgnoreCase('ce') && user.name.matches('^Ali.*') && user.name.lowerAscii() == 'alice'",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            cache: CelQueryCache.Disabled);
        Assert.Contains("ILIKE", pg.WhereClause, StringComparison.Ordinal);
        Assert.Contains("ESCAPE '\\'", pg.WhereClause, StringComparison.Ordinal);
        Assert.Contains(" ~ ", pg.WhereClause, StringComparison.Ordinal);
        Assert.Contains("LOWER(", pg.WhereClause, StringComparison.Ordinal);

        CelSqlQuery cosmos = CelSqlQueryTranslator.Translate(
            "user.name.containsIgnoreCase('ali') && user.name.startsWithIgnoreCase('al') && user.name.endsWithIgnoreCase('ce') && user.name.matches('^Ali.*')",
            CelQueryDialects.Cosmos,
            rootSource: "c",
            cache: CelQueryCache.Disabled);
        Assert.Contains("CONTAINS(c.user.name, @p0, true)", cosmos.WhereClause, StringComparison.Ordinal);
        Assert.Contains("STARTSWITH(c.user.name, @p1, true)", cosmos.WhereClause, StringComparison.Ordinal);
        Assert.Contains("ENDSWITH(c.user.name, @p2, true)", cosmos.WhereClause, StringComparison.Ordinal);
        Assert.Contains("RegexMatch(c.user.name, @p3)", cosmos.WhereClause, StringComparison.Ordinal);

        CelSqlQuery sqlServer = CelSqlQueryTranslator.Translate(
            "user.name.containsIgnoreCase('ali') && user.name.toLower() == 'alice'",
            CelQueryDialects.SqlServer,
            rootSource: "doc",
            cache: CelQueryCache.Disabled);
        Assert.Contains("LOWER(JSON_VALUE(doc, '$.user.name'))", sqlServer.WhereClause, StringComparison.Ordinal);

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("user.name.matches('^Ali.*')", CelQueryDialects.SqlServer, cache: CelQueryCache.Disabled));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("user.name.matches('^Ali.*')", CelQueryDialects.Sqlite, cache: CelQueryCache.Disabled));
    }

    [Fact]
    public void TranslateSqlite_ExecutesSelectAndCaseInsensitiveSearchAgainstRealSqlite()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        using (SqliteCommand setup = conn.CreateCommand())
        {
            setup.CommandText = """
                CREATE TABLE docs (doc TEXT NOT NULL);
                INSERT INTO docs VALUES ('{"id":1,"user":{"name":"Alice"}}');
                INSERT INTO docs VALUES ('{"id":2,"user":{"name":"Bob"}}');
                """;
            setup.ExecuteNonQuery();
        }

        string selectList = CelSqlQueryTranslator.TranslateSelect("id, user.name as userName", CelQueryDialects.Sqlite, rootSource: "doc", cache: CelQueryCache.Disabled);
        CelSqlQuery where = CelSqlQueryTranslator.Translate(
            "user.name.containsIgnoreCase('ALI') && user.name.startsWithIgnoreCase('al') && user.name.endsWithIgnoreCase('CE')",
            CelQueryDialects.Sqlite,
            rootSource: "doc",
            cache: CelQueryCache.Disabled);

        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = where.ToSelectSql("docs", selectList);
        foreach (CelQueryParameter p in where.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
        }

        using SqliteDataReader reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal("Alice", reader.GetString(1));
        Assert.False(reader.Read());
    }

    [Fact]
    public void MongoAndLinq_SupportMatchesAndCaseInsensitiveHelpers()
    {
        string mongoMatches = MongoFilterTranslator.Translate("user.name.matches('^Ali.*')", cache: CelQueryCache.Disabled);
        Assert.Equal("""{"user.name":{"$regex":"^Ali.*"}}""", mongoMatches);

        string mongoIgnoreCase = MongoFilterTranslator.Translate(
            "user.name.containsIgnoreCase('a.b') && user.name.startsWithIgnoreCase('al') && user.name.endsWithIgnoreCase('ce')",
            cache: CelQueryCache.Disabled);
        Assert.Contains("\"$options\":\"i\"", mongoIgnoreCase, StringComparison.Ordinal);
        Assert.Contains("a\\\\.b", mongoIgnoreCase, StringComparison.Ordinal);

        var items = new[]
        {
            new SearchEntity { Id = 1, Name = "Alice" },
            new SearchEntity { Id = 2, Name = "Bob" },
        }.AsQueryable();

        List<SearchEntity> matched = items
            .WhereCel("name.containsIgnoreCase('ALI') && name.startsWithIgnoreCase('al') && name.endsWithIgnoreCase('CE') && name.lowerAscii() == 'alice' && name.matches('^A.*e$')", cache: CelQueryCache.Disabled)
            .ToList();

        Assert.Single(matched);
        Assert.Equal(1, matched[0].Id);
    }

    private sealed class SearchEntity
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }
}
