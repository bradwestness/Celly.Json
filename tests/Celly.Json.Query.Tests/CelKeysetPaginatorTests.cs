using System.Text.Json;
using Celly.Ast;
using Celly.Values;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Celly.Json.Query.Tests;

public sealed class CelKeysetPaginatorTests
{
    [Fact]
    public void TranslateKeyset_SingleKey_AscAndDesc_AfterAndBefore()
    {
        CelSqlQuery ascAfter = CelSqlQueryTranslator.TranslateKeyset(
            "id asc",
            [42],
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");
        Assert.Equal("(((doc #>> '{\"id\"}')::double precision) > @p0)", ascAfter.WhereClause);
        Assert.Single(ascAfter.Parameters);
        Assert.Equal(42L, ascAfter.Parameters[0].Value);

        CelSqlQuery descAfter = CelSqlQueryTranslator.TranslateKeyset(
            "id desc",
            [42],
            CelQueryDialects.PostgresJsonb,
            CelKeysetDirection.After,
            rootSource: "doc");
        Assert.Equal("(((doc #>> '{\"id\"}')::double precision) < @p0)", descAfter.WhereClause);

        CelSqlQuery descBefore = CelSqlQueryTranslator.TranslateKeyset(
            "id desc",
            [42],
            CelQueryDialects.PostgresJsonb,
            CelKeysetDirection.Before,
            rootSource: "doc");
        Assert.Equal("(((doc #>> '{\"id\"}')::double precision) > @p0)", descBefore.WhereClause);
    }

    [Fact]
    public void TranslateKeyset_UniformMultiKey_UsesRowValueTupleOnSupportingDialects()
    {
        CelSqlQuery pg = CelSqlQueryTranslator.TranslateKeyset(
            "createdAt desc, id desc",
            ["2026-01-15T00:00:00Z", 100],
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal(
            "(((doc #>> '{\"createdAt\"}'), ((doc #>> '{\"id\"}')::double precision)) < (@p0, @p1))",
            pg.WhereClause);
        Assert.Equal(2, pg.Parameters.Count);
        Assert.Equal("2026-01-15T00:00:00Z", pg.Parameters[0].Value);
        Assert.Equal(100L, pg.Parameters[1].Value);

        CelSqlQuery mysql = CelSqlQueryTranslator.TranslateKeyset(
            "createdAt asc, id asc",
            ["2026-01-15T00:00:00Z", 100],
            CelQueryDialects.MySql,
            rootSource: "doc");

        Assert.Equal(
            "(((doc ->> '$.createdAt'), CAST((doc ->> '$.id') AS DOUBLE)) > (@p0, @p1))",
            mysql.WhereClause);
    }

    [Fact]
    public void TranslateKeyset_MixedDirectionOrNonTupleDialect_EmitsLexicographicDisjunction()
    {
        CelSqlQuery pgMixed = CelSqlQueryTranslator.TranslateKeyset(
            "priority desc, id asc",
            [5, 100],
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal(
            "((((doc #>> '{\"priority\"}')::double precision) < @p0) OR ((((doc #>> '{\"priority\"}')::double precision) = @p0) AND (((doc #>> '{\"id\"}')::double precision) > @p1)))",
            pgMixed.WhereClause);

        CelSqlQuery sqlServer = CelSqlQueryTranslator.TranslateKeyset(
            "createdAt desc, id desc",
            ["2026-01-15T00:00:00Z", 100],
            CelQueryDialects.SqlServer,
            rootSource: "doc");

        Assert.Contains(" OR ", sqlServer.WhereClause, StringComparison.Ordinal);
        Assert.Contains("JSON_VALUE(doc, '$.createdAt') < @p0", sqlServer.WhereClause, StringComparison.Ordinal);
        Assert.Contains("CAST(JSON_VALUE(doc, '$.id') AS FLOAT) < @p1", sqlServer.WhereClause, StringComparison.Ordinal);

        CelSqlQuery cosmos = CelSqlQueryTranslator.TranslateKeyset(
            "createdAt desc, id desc",
            ["2026-01-15T00:00:00Z", 100],
            CelQueryDialects.Cosmos,
            rootSource: "c");

        Assert.Equal("((c.createdAt < @p0) OR ((c.createdAt = @p0) AND (c.id < @p1)))", cosmos.WhereClause);
    }

    [Fact]
    public void TranslateKeyset_CombinesWithFilterAndOffsetParameters()
    {
        CelSqlQuery filter = CelSqlQueryTranslator.Translate(
            "status == 'active'",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        CelSqlQuery keyset = CelSqlQueryTranslator.TranslateKeyset(
            "createdAt desc, id desc",
            ["2026-01-15T00:00:00Z", 100],
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            parameterStartIndex: filter.Parameters.Count);

        CelSqlQuery combined = filter.CombineAnd(keyset);
        Assert.Equal(3, combined.Parameters.Count);
        Assert.Equal("@p0", combined.Parameters[0].Name);
        Assert.Equal("@p1", combined.Parameters[1].Name);
        Assert.Equal("@p2", combined.Parameters[2].Name);
        Assert.Contains("(@p1, @p2)", combined.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void CombineAnd_ThrowsOnDuplicateParameterName()
    {
        CelSqlQuery a = CelSqlQueryTranslator.Translate("status == 'active'", CelQueryDialects.Sqlite, rootSource: "doc");
        CelSqlQuery b = CelSqlQueryTranslator.Translate("age > 10", CelQueryDialects.Sqlite, rootSource: "doc");

        Assert.Throws<ArgumentException>(() => a.CombineAnd(b));
    }

    [Fact]
    public void TranslateKeyset_SqliteLiveOracle_MatchesOffsetPaginationForUniformAndMixedOrders()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();

        using (SqliteCommand create = conn.CreateCommand())
        {
            create.CommandText = "CREATE TABLE items (doc TEXT NOT NULL)";
            create.ExecuteNonQuery();
        }

        (int Priority, int Id, string Status)[] rows =
        [
            (3, 1, "active"),
            (3, 2, "active"),
            (2, 3, "active"),
            (2, 4, "inactive"),
            (2, 5, "active"),
            (1, 6, "active"),
        ];

        foreach (var r in rows)
        {
            using SqliteCommand ins = conn.CreateCommand();
            ins.CommandText = "INSERT INTO items (doc) VALUES (@d)";
            ins.Parameters.AddWithValue("@d", JsonSerializer.Serialize(new { priority = r.Priority, id = r.Id, status = r.Status }));
            ins.ExecuteNonQuery();
        }

        // Page 1 cursor: last row of page 1 (priority=3, id=2) under "priority desc, id asc" with filter status == 'active'
        CelSqlQuery filter = CelSqlQueryTranslator.Translate("status == 'active'", CelQueryDialects.Sqlite, rootSource: "doc");
        CelSqlQuery keyset = CelSqlQueryTranslator.TranslateKeyset(
            "priority desc, id asc",
            [3, 2],
            CelQueryDialects.Sqlite,
            rootSource: "doc",
            parameterStartIndex: filter.Parameters.Count);
        CelSqlQuery combined = filter.CombineAnd(keyset);
        string orderBy = CelSqlQueryTranslator.TranslateOrderBy("priority desc, id asc", CelQueryDialects.Sqlite, rootSource: "doc");

        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = combined.ToSelectSql("items", "json_extract(doc, '$.id')", orderBy);
        foreach (CelQueryParameter p in combined.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
        }

        var page2Ids = new List<long>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            page2Ids.Add(reader.GetInt64(0));
        }

        // Remaining active items after (3, 2) in (priority desc, id asc) order are ids 3, 5, 6
        Assert.Equal([3L, 5L, 6L], page2Ids);
    }

    [Fact]
    public void TranslateKeyset_RespectsMappingPolicyStripRootAndNormalizesTypes()
    {
        var mapping = new CelFieldMapping().Map("created", "meta.createdAt");
        var policy = new CelQueryPolicy { AllowedFields = new HashSet<string> { "created", "id" } };
        var dt = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");

        CelSqlQuery q = CelSqlQueryTranslator.TranslateKeyset(
            "doc.created desc, doc.id desc",
            [dt, guid],
            CelQueryDialects.PostgresJsonb,
            rootSource: "payload",
            stripRootVariable: "doc",
            policy: policy,
            mapping: mapping);

        Assert.Contains("payload #>> '{\"meta\",\"createdAt\"}'", q.WhereClause, StringComparison.Ordinal);
        Assert.Equal("2026-06-01T12:00:00.0000000+00:00", q.Parameters[0].Value);
        Assert.Equal("11111111-2222-3333-4444-555555555555", q.Parameters[1].Value);
    }

    [Fact]
    public void TranslateKeyset_ValidatesErrors()
    {
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateKeyset("a desc, b asc", [1], CelQueryDialects.PostgresJsonb));

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateKeyset("a desc", [null], CelQueryDialects.PostgresJsonb));

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateKeyset("a + 1 desc", [5], CelQueryDialects.PostgresJsonb));
    }

    [Fact]
    public void TranslatePartial_AbacPolicyAndUserFilterPushdown()
    {
        using JsonDocument userCtx = JsonDocument.Parse("""
            {
              "user": {
                "tenantId": "tenant-42",
                "roles": ["member"]
              }
            }
            """);

        CelAbstractSyntax policyAst = CelEnv.Default.Parse("'admin' in user.roles || doc.tenantId == user.tenantId").Ast!;
        CelAbstractSyntax filterAst = CelEnv.Default.Parse("doc.status == 'open' && doc.total >= 50").Ast!;
        CelAbstractSyntax combined = CelPartialEvaluator.CombineAnd(policyAst, filterAst);

        CelSqlQuery sql = CelSqlQueryTranslator.TranslatePartial(
            combined,
            new JsonElementActivation(userCtx.RootElement),
            CelQueryDialects.PostgresJsonb,
            rootSource: "data",
            stripRootVariable: "doc");

        Assert.Contains("data #>> '{\"tenantId\"}'", sql.WhereClause, StringComparison.Ordinal);
        Assert.Contains("data #>> '{\"status\"}'", sql.WhereClause, StringComparison.Ordinal);
        Assert.Equal(3, sql.Parameters.Count);
        Assert.Equal("tenant-42", sql.Parameters[0].Value);
        Assert.Equal("open", sql.Parameters[1].Value);
        Assert.Equal(50L, sql.Parameters[2].Value);

        // String overload with admin user folds away tenant check completely
        using JsonDocument adminCtx = JsonDocument.Parse("""{"user":{"tenantId":"tenant-42","roles":["admin"]}}""");
        CelSqlQuery adminSql = CelSqlQueryTranslator.TranslatePartial(
            "('admin' in user.roles || doc.tenantId == user.tenantId) && doc.status == 'open'",
            new JsonElementActivation(adminCtx.RootElement),
            CelQueryDialects.MySql,
            rootSource: "data",
            stripRootVariable: "doc");

        Assert.DoesNotContain("tenantId", adminSql.WhereClause, StringComparison.Ordinal);
        Assert.Single(adminSql.Parameters);
        Assert.Equal("open", adminSql.Parameters[0].Value);
    }
}
