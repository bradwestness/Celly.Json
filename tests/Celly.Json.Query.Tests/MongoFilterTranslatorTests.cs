namespace Celly.Json.Query.Tests;

public sealed class MongoFilterTranslatorTests
{
    [Fact]
    public void TranslatesLogicalComparisonInHasRegexAndComprehensions()
    {
        Assert.Equal(
            """{"$and":[{"user.age":{"$gte":18}},{"user.active":true}]}""",
            MongoFilterTranslator.Translate("user.age >= 18 && user.active"));

        Assert.Equal(
            """{"user.roles":"admin"}""",
            MongoFilterTranslator.Translate("'admin' in user.roles"));

        Assert.Equal(
            """{"tier":{"$in":["pro","enterprise"]}}""",
            MongoFilterTranslator.Translate("tier in ['pro', 'enterprise']"));

        Assert.Equal(
            """{"user.email":{"$exists":true}}""",
            MongoFilterTranslator.Translate("has(user.email)"));

        Assert.Equal(
            """{"user.name":{"$regex":"^Al"}}""",
            MongoFilterTranslator.Translate("user.name.startsWith('Al')"));

        Assert.Equal(
            """{"items":{"$elemMatch":{"$and":[{"price":{"$gte":50}},{"qty":{"$gt":0}}]}}}""",
            MongoFilterTranslator.Translate("items.exists(i, i.price >= 50 && i.qty > 0)"));

        Assert.Equal(
            """{"user.roles":{"$size":2}}""",
            MongoFilterTranslator.Translate("size(user.roles) == 2"));
    }

    [Fact]
    public void TranslatesOrNotFlippedComparisonsAllAndStripRoot()
    {
        Assert.Equal(
            """{"$or":[{"user.age":{"$lte":18}},{"$nor":[{"user.active":true}]}]}""",
            MongoFilterTranslator.Translate("18 >= user.age || !user.active"));

        Assert.Equal(
            """{"user.name":{"$regex":"ce$"}}""",
            MongoFilterTranslator.Translate("order.user.name.endsWith('ce')", stripRootVariable: "order"));

        Assert.Equal(
            """{"user.name":{"$regex":"li"}}""",
            MongoFilterTranslator.Translate("user.name.contains('li')"));

        Assert.Equal(
            """{"items":{"$not":{"$elemMatch":{"$nor":[{"qty":{"$gt":0}}]}}}}""",
            MongoFilterTranslator.Translate("items.all(i, i.qty > 0)"));

        Assert.Equal("{}", MongoFilterTranslator.Translate("true"));
        Assert.Contains("$expr", MongoFilterTranslator.Translate("false"), StringComparison.Ordinal);

        Assert.Throws<CelQueryTranslationException>(() => MongoFilterTranslator.Translate("items.map(i, i.qty)"));
        Assert.Throws<CelQueryTranslationException>(() => MongoFilterTranslator.Translate("user.a == user.b"));
    }

    [Fact]
    public void TranslatesSchemaCheckedNullDoubleUintAndBracketPaths()
    {
        CelEnv env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "score": { "type": "number" },
                "note": { "type": ["string", "null"] },
                "active": { "type": "boolean" }
              }
            }
            """);

        string filter = MongoFilterTranslator.Translate("score >= 90.5 && active != false", env);
        Assert.Contains("90.5", filter, StringComparison.Ordinal);

        string nullFilter = MongoFilterTranslator.Translate("note == null");
        Assert.Contains("null", nullFilter, StringComparison.Ordinal);

        Assert.Equal(
            """{"user.first-name":"Ada"}""",
            MongoFilterTranslator.Translate("user['first-name'] == 'Ada'"));

        Assert.Throws<CelQueryTranslationException>(() => MongoFilterTranslator.Translate("score == 'bad'", env));
        Assert.Throws<CelQueryTranslationException>(() => MongoFilterTranslator.Translate("score >="));
    }
}
