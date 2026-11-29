using MongoDB.Bson;
using MongoDB.Driver;
using Testcontainers.MongoDb;

namespace Celly.Json.Query.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class MongoDbIntegrationTests : IAsyncLifetime
{
    private readonly MongoDbContainer _container = new MongoDbBuilder("mongo:8.0").Build();

    private IMongoCollection<BsonDocument> _collection = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var client = new MongoClient(_container.GetConnectionString());
        IMongoDatabase db = client.GetDatabase("celly_test");
        _collection = db.GetCollection<BsonDocument>("docs");

        List<BsonDocument> docs = QueryTestDataset.SeedDocs
            .Select(d => BsonDocument.Parse(d.Json))
            .ToList();
        await _collection.InsertManyAsync(docs);
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    [Theory]
    [MemberData(nameof(QueryTestDataset.Expressions), MemberType = typeof(QueryTestDataset))]
    public async Task MongoDbFilter_MatchesInMemoryCellyOracle(string celExpression)
    {
        List<string> expectedIds = QueryTestDataset.EvaluateOracle(celExpression);
        string filterJson = MongoFilterTranslator.Translate(celExpression);

        FilterDefinition<BsonDocument> filter = new JsonFilterDefinition<BsonDocument>(filterJson);
        List<BsonDocument> results = await _collection.Find(filter).ToListAsync();

        List<string> actualIds = results
            .Select(d => d["id"].AsString)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expectedIds, actualIds);
    }
}
