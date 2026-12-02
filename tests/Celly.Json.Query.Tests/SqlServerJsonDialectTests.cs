namespace Celly.Json.Query.Tests;

public sealed class SqlServerJsonDialectTests
{
    [Fact]
    public void TranslatesJsonValueCastsAndOpenJson()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "user.age >= 18 && user.active && has(user.email) && 'admin' in user.roles",
            CelQueryDialects.SqlServer,
            rootSource: "doc");

        Assert.Contains("CAST(JSON_VALUE(doc, '$.user.age') AS FLOAT) >= @p0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(JSON_VALUE(doc, '$.user.active') = 'true')", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(JSON_PATH_EXISTS(doc, '$.user.email') = 1)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("EXISTS (SELECT 1 FROM OPENJSON(doc, '$.user.roles') WHERE [value] = @p1)", q.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslatesExistsComprehensionOverOpenJson()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "items.exists(i, i.price >= 50)",
            CelQueryDialects.SqlServer,
            rootSource: "doc");

        Assert.Equal("EXISTS (SELECT 1 FROM OPENJSON(doc, '$.items') AS _e0 WHERE (CAST(JSON_VALUE(_e0.[value], '$.price') AS FLOAT) >= @p0))", q.WhereClause);
    }

    [Fact]
    public void SchemaTypedIntegerKeepsBigIntCast_UntypedWidensToFloat()
    {
        CelSqlQuery untyped = CelSqlQueryTranslator.Translate("score > 85", CelQueryDialects.SqlServer, rootSource: "doc");
        Assert.Equal("(CAST(JSON_VALUE(doc, '$.score') AS FLOAT) > @p0)", untyped.WhereClause);
        Assert.Equal(85L, untyped.Parameters[0].Value);

        CelEnv env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "age": { "type": "integer" }
              }
            }
            """);

        CelSqlQuery typed = CelSqlQueryTranslator.Translate("age >= 18", CelQueryDialects.SqlServer, env, rootSource: "doc");
        Assert.Equal("(CAST(JSON_VALUE(doc, '$.age') AS BIGINT) >= @p0)", typed.WhereClause);
    }
}
