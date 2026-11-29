namespace Celly.Json.Query.Tests;

public sealed class CosmosSqlDialectTests
{
    [Fact]
    public void TranslatesCorePolicyExpression()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "user.age >= 18 && user.active && 'admin' in user.roles",
            CelQueryDialects.Cosmos);

        Assert.Equal("(((c.user.age >= @p0) AND c.user.active) AND ARRAY_CONTAINS(c.user.roles, @p1))", q.WhereClause);
        Assert.Equal(2, q.Parameters.Count);
        Assert.Equal(18L, q.Parameters[0].Value);
        Assert.Equal("admin", q.Parameters[1].Value);
    }

    [Fact]
    public void TranslatesHasStringFunctionsAndComprehensions()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "has(user.email) && user.name.startsWith('Al') && items.exists(i, i.price >= 50)",
            CelQueryDialects.Cosmos);

        Assert.Contains("IS_DEFINED(c.user.email)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("STARTSWITH(c.user.name, @p0)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("EXISTS(SELECT VALUE _e0 FROM _e0 IN c.items WHERE (_e0.price >= @p1))", q.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void UsesSchemaCheckedTypesForSize()
    {
        CelEnv env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "roles": { "type": "array", "items": { "type": "string" } }
              }
            }
            """);

        CelSqlQuery q = CelSqlQueryTranslator.Translate("size(name) > 3 && size(roles) >= 1", CelQueryDialects.Cosmos, env);
        Assert.Contains("LENGTH(c.name)", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("ARRAY_LENGTH(c.roles)", q.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void EscapesNonIdentifierFieldNamesSafely()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate("user['first-name'] == 'Ada'", CelQueryDialects.Cosmos);
        Assert.Equal("(c.user[\"first-name\"] = @p0)", q.WhereClause);
    }
}
