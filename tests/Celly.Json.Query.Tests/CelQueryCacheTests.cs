using System.Linq.Expressions;
using System.Text.Json;

namespace Celly.Json.Query.Tests;

public sealed class CelQueryCacheTests
{
    private sealed record SampleItem(string Tier, int Age);

    [Fact]
    public void CachesSqlOrderByMongoAndLinqTranslationsWithHitMissTracking()
    {
        var cache = new CelQueryCache(maxEntries: 16);
        Assert.Equal(16, cache.MaxEntries);

        // SQL WHERE caching (distinct dialects get distinct entries)
        CelSqlQuery pg1 = cache.GetOrTranslateSql("tier == 'pro'", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        CelSqlQuery pg2 = cache.GetOrTranslateSql("tier == 'pro'", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        CelSqlQuery cosmos = cache.GetOrTranslateSql("tier == 'pro'", CelQueryDialects.Cosmos, rootSource: "c");
        Assert.Same(pg1, pg2);
        Assert.NotSame(pg1, cosmos);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(2, cache.Misses);

        // SQL ORDER BY caching
        string order1 = cache.GetOrTranslateOrderBy("age desc, tier asc", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        string order2 = cache.GetOrTranslateOrderBy("age desc, tier asc", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        Assert.Same(order1, order2);

        // MongoDB filter caching (compact vs indented)
        string mongo1 = cache.GetOrTranslateMongo("tier == 'pro'");
        string mongo2 = cache.GetOrTranslateMongo("tier == 'pro'");
        string mongoIndented = cache.GetOrTranslateMongo("tier == 'pro'", writerOptions: new JsonWriterOptions { Indented = true });
        Assert.Same(mongo1, mongo2);
        Assert.NotEqual(mongo1, mongoIndented);

        // LINQ predicate & key-selector caching
        Expression<Func<SampleItem, bool>> pred1 = cache.GetOrTranslateLinq<SampleItem>("tier == 'pro' && age >= 18");
        Expression<Func<SampleItem, bool>> pred2 = cache.GetOrTranslateLinq<SampleItem>("tier == 'pro' && age >= 18");
        Assert.Same(pred1, pred2);

        SampleItem[] items = [new("pro", 25), new("free", 30)];
        Assert.Single(items.AsQueryable().Where(pred1).ToArray());

        LambdaExpression key1 = cache.GetOrTranslateKeySelector<SampleItem>("age");
        LambdaExpression key2 = cache.GetOrTranslateKeySelector<SampleItem>("age");
        Assert.Same(key1, key2);

        Assert.Equal(7, cache.Count);
        Assert.Equal(5, cache.Hits);
        Assert.Equal(7, cache.Misses);

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Hits);
        Assert.Equal(0, cache.Misses);
    }

    [Fact]
    public void EvictsLeastRecentlyUsedEntriesWhenFullAndValidatesCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelQueryCache(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelQueryCache(-5));

        var cache = new CelQueryCache(maxEntries: 2);
        CelSqlQuery q1 = cache.GetOrTranslateSql("a == 1", CelQueryDialects.Sqlite);
        CelSqlQuery q2 = cache.GetOrTranslateSql("b == 2", CelQueryDialects.Sqlite);

        // Touch q1 so q2 becomes least recently used
        Assert.Same(q1, cache.GetOrTranslateSql("a == 1", CelQueryDialects.Sqlite));

        // Inserting q3 triggers non-blocking background eviction of q2, retaining q1 and q3
        CelSqlQuery q3 = cache.GetOrTranslateSql("c == 3", CelQueryDialects.Sqlite);
        Assert.True(SpinWait.SpinUntil(() => cache.Count <= 2, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, cache.Count);
        Assert.Same(q1, cache.GetOrTranslateSql("a == 1", CelQueryDialects.Sqlite));
        Assert.Same(q3, cache.GetOrTranslateSql("c == 3", CelQueryDialects.Sqlite));
        Assert.NotSame(q2, cache.GetOrTranslateSql("b == 2", CelQueryDialects.Sqlite));
    }

    [Fact]
    public void TranslatorsCacheByDefaultAndSupportDisabledOptOut()
    {
        Assert.True(CelQueryCache.Default.IsEnabled);
        Assert.False(CelQueryCache.Disabled.IsEnabled);

        CelSqlQuery cached1 = CelSqlQueryTranslator.Translate("tier == 'default-cached'", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        CelSqlQuery cached2 = CelSqlQueryTranslator.Translate("tier == 'default-cached'", CelQueryDialects.PostgresJsonb, rootSource: "doc");
        Assert.Same(cached1, cached2);

        CelSqlQuery uncached1 = CelSqlQueryTranslator.Translate("tier == 'default-cached'", CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: CelQueryCache.Disabled);
        CelSqlQuery uncached2 = CelSqlQueryTranslator.Translate("tier == 'default-cached'", CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: CelQueryCache.Disabled);
        Assert.NotSame(uncached1, uncached2);

        Expression<Func<SampleItem, bool>> linq1 = CelLinqExpressionTranslator.Translate<SampleItem>("tier == 'default-cached'");
        Expression<Func<SampleItem, bool>> linq2 = CelLinqExpressionTranslator.Translate<SampleItem>("tier == 'default-cached'");
        Assert.Same(linq1, linq2);
    }
}
