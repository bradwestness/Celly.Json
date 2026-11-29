using System.Text;
using Microsoft.Azure.Cosmos;
using Newtonsoft.Json.Linq;
using Testcontainers.CosmosDb;

namespace Celly.Json.Query.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class CosmosDbIntegrationTests : IAsyncLifetime, IDisposable
{
    private readonly CosmosDbContainer _container = new CosmosDbBuilder("mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-preview").Build();

    private CosmosClient _client = null!;
    private Container _cosmosContainer = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        _client = new CosmosClient(
            _container.GetConnectionString(),
            new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                HttpClientFactory = () => _container.HttpClient,
            });

        Database db = await _client.CreateDatabaseIfNotExistsAsync("celly_test");
        _cosmosContainer = await db.CreateContainerIfNotExistsAsync("docs", "/id");

        foreach ((string id, string json) in QueryTestDataset.SeedDocs)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            using ResponseMessage resp = await _cosmosContainer.CreateItemStreamAsync(stream, new PartitionKey(id));
            resp.EnsureSuccessStatusCode();
        }
    }

    public void Dispose() => _client?.Dispose();

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        await _container.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(QueryTestDataset.Expressions), MemberType = typeof(QueryTestDataset))]
    public async Task CosmosDbSql_MatchesInMemoryCellyOracle(string celExpression)
    {
        List<string> expectedIds = QueryTestDataset.EvaluateOracle(celExpression);
        CelSqlQuery query = CelSqlQueryTranslator.Translate(celExpression, CelQueryDialects.Cosmos, rootSource: "c");

        var queryDef = new QueryDefinition(query.ToSelectSql("c", "c.id"));
        foreach (CelQueryParameter p in query.Parameters)
        {
            queryDef = queryDef.WithParameter(p.Name, p.Value);
        }

        List<string> actualIds = [];
        using FeedIterator<JObject> iterator = _cosmosContainer.GetItemQueryIterator<JObject>(queryDef);
        while (iterator.HasMoreResults)
        {
            FeedResponse<JObject> page = await iterator.ReadNextAsync();
            foreach (JObject item in page)
            {
                actualIds.Add(item["id"]!.Value<string>()!);
            }
        }

        actualIds.Sort(StringComparer.Ordinal);
        Assert.Equal(expectedIds, actualIds);
    }
}
