namespace Celly.Json.Query.Tests;

public sealed class CelSqlQueryTranslatorTests
{
    public static IEnumerable<object[]> AllDialects
    => [
        [CelQueryDialects.Cosmos],
        [CelQueryDialects.PostgresJsonb],
        [CelQueryDialects.SqlServer],
        [CelQueryDialects.Sqlite],
    ];

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void TranslatesArithmeticTernaryNullAndStringOperations(ICelQueryDialect dialect)
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "(a + b - c * 2 / 4 % 3) == -1 && (flag ? x : y) != null && null == z && name.endsWith('z') && name.contains('m') && roles.exists(r, r == 'admin')",
            dialect,
            rootSource: "doc");

        Assert.NotEmpty(q.WhereClause);
        Assert.NotEmpty(q.Parameters);
        Assert.StartsWith("SELECT id FROM docs WHERE ", q.ToSelectSql("docs", "id"), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void TranslatesStripRootVariableEmptyInAndBooleans(ICelQueryDialect dialect)
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "order.amount >= 10 && !(order.tier in []) && true && !false",
            dialect,
            rootSource: "doc",
            stripRootVariable: "order");

        Assert.NotEmpty(q.WhereClause);
        Assert.DoesNotContain("order", q.WhereClause, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void TranslatesSchemaCheckedMapKeyInAndSize(ICelQueryDialect dialect)
    {
        CelEnv env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "tags": { "type": "array", "items": { "type": "string" } },
                "labels": { "type": "object", "additionalProperties": { "type": "string" } }
              }
            }
            """);

        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "'env' in labels && size(name) > 2 && size(tags) >= 1 && 'vip' in tags",
            dialect,
            env,
            rootSource: "doc");

        Assert.NotEmpty(q.WhereClause);
    }

    [Fact]
    public void ThrowsCelQueryTranslationExceptionOnInvalidOrUnsupportedExpressions()
    {
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("user.age >=", CelQueryDialects.Cosmos));

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("items.map(i, i.price)", CelQueryDialects.Cosmos));

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("user.name.unknownFunc('^a')", CelQueryDialects.Cosmos));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void TranslatesDoubleBoolScalarComprehensionsAndQuotedPaths(ICelQueryDialect dialect)
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "user['first-name'] == 'Ada' && score >= 95.5 && active == true && nums.exists(n, n > 5) && scores.exists(s, s > 1.5)",
            dialect,
            rootSource: "doc");

        Assert.NotEmpty(q.WhereClause);
        Assert.Equal(4, q.Parameters.Count);
    }
}
