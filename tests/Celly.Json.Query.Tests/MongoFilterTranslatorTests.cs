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
}
