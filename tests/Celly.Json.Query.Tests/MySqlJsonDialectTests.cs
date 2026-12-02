using Xunit;

namespace Celly.Json.Query.Tests;

public sealed class MySqlJsonDialectTests
{
    private static readonly CelEnv SchemaEnv = JsonSchemaEnv.Create("""
        {
          "type": "object",
          "properties": {
            "id": { "type": "integer" },
            "name": { "type": "string" },
            "score": { "type": "number" },
            "active": { "type": "boolean" },
            "roles": { "type": "array", "items": { "type": "string" } },
            "items": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "price": { "type": "number" },
                  "sku": { "type": "string" }
                }
              }
            }
          }
        }
        """);

    [Fact]
    public void TranslatesScalarComparisonsAndBooleanPredicates()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "active && id >= 10 && score < 99.5 && name == 'Alice'",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");

        Assert.Equal("MySql", CelQueryDialects.MySql.Name);
        Assert.True(CelQueryDialects.MySql.SupportsRowValueComparison);
        Assert.Contains("((doc ->> '$.active') = 'true')", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("CAST((doc ->> '$.id') AS SIGNED) >= @p0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("CAST((doc ->> '$.score') AS DOUBLE) < @p1", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(doc ->> '$.name') = @p2", q.WhereClause, StringComparison.Ordinal);
        Assert.Equal(3, q.Parameters.Count);
    }

    [Fact]
    public void TranslatesHasFieldAndArrayContains()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "has(user.email) && 'admin' in roles",
            CelQueryDialects.MySql,
            rootSource: "doc");

        Assert.Contains("(JSON_CONTAINS_PATH(doc, 'one', '$.user.email') = 1)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(JSON_CONTAINS(doc, JSON_ARRAY(@p0), '$.roles') = 1)", q.WhereClause, StringComparison.Ordinal);
        Assert.Single(q.Parameters);
        Assert.Equal("admin", q.Parameters[0].Value);
    }

    [Fact]
    public void TranslatesStringFunctionsRegexAndSize()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "name.startsWith('Al') && name.endsWith('ce') && name.contains('li') && name.matches('^A.*e$') && size(name) > 2 && size(roles) >= 1",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");

        Assert.Contains("LEFT((doc ->> '$.name'), CHAR_LENGTH(@p0)) = @p0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("RIGHT((doc ->> '$.name'), CHAR_LENGTH(@p1)) = @p1", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("LOCATE(@p2, (doc ->> '$.name')) > 0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("REGEXP_LIKE((doc ->> '$.name'), @p3)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("CHAR_LENGTH((doc ->> '$.name')) > @p4", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("JSON_LENGTH(doc, '$.roles') >= @p5", q.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslatesComprehensionsAndConditional()
    {
        CelSqlQuery existsQ = CelSqlQueryTranslator.Translate(
            "items.exists(i, i.price > 25.0)",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");
        Assert.Contains("JSON_TABLE(doc, '$.items[*]' COLUMNS (val JSON PATH '$')) AS _e0", existsQ.WhereClause, StringComparison.Ordinal);
        Assert.Contains("CAST((_e0.val ->> '$.price') AS DOUBLE) > @p0", existsQ.WhereClause, StringComparison.Ordinal);

        CelSqlQuery allQ = CelSqlQueryTranslator.Translate(
            "roles.all(r, r != 'banned')",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");
        Assert.Contains("NOT EXISTS (SELECT 1 FROM JSON_TABLE(doc, '$.roles[*]' COLUMNS (val JSON PATH '$')) AS _e0", allQ.WhereClause, StringComparison.Ordinal);
        Assert.Contains("JSON_UNQUOTE(_e0.val) <> @p0", allQ.WhereClause, StringComparison.Ordinal);

        CelSqlQuery condQ = CelSqlQueryTranslator.Translate(
            "(active ? score : 0.0) > 10.0",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");
        Assert.Contains("CASE WHEN", condQ.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslatesSelectWithBacktickAliasesAndJsonExtractForComposites()
    {
        string select = CelSqlQueryTranslator.TranslateSelect(
            "id, name, roles as user_roles",
            CelQueryDialects.MySql,
            env: SchemaEnv,
            rootSource: "doc");

        Assert.Contains("CAST((doc ->> '$.id') AS SIGNED) AS `id`", select, StringComparison.Ordinal);
        Assert.Contains("(doc ->> '$.name') AS `name`", select, StringComparison.Ordinal);
        Assert.Contains("JSON_EXTRACT(doc, '$.roles') AS `user_roles`", select, StringComparison.Ordinal);
    }

    [Fact]
    public void UntypedIntegerLiteralWidensToDouble()
    {
        CelSqlQuery untyped = CelSqlQueryTranslator.Translate("score > 85", CelQueryDialects.MySql, rootSource: "doc");
        Assert.Equal("(CAST((doc ->> '$.score') AS DOUBLE) > @p0)", untyped.WhereClause);
        Assert.Equal(85L, untyped.Parameters[0].Value);
    }
}
