using Npgsql;
using Testcontainers.PostgreSql;

namespace Celly.Json.Query.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class PostgresJsonbIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();

        await using (var create = new NpgsqlCommand("CREATE TABLE docs (id TEXT PRIMARY KEY, doc JSONB NOT NULL);", conn))
        {
            await create.ExecuteNonQueryAsync();
        }

        foreach ((string id, string json) in QueryTestDataset.SeedDocs)
        {
            await using var ins = new NpgsqlCommand("INSERT INTO docs (id, doc) VALUES (@id, @doc::jsonb);", conn);
            ins.Parameters.AddWithValue("id", id);
            ins.Parameters.AddWithValue("doc", json);
            await ins.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    [Theory]
    [MemberData(nameof(QueryTestDataset.Expressions), MemberType = typeof(QueryTestDataset))]
    public async Task PostgresJsonb_MatchesInMemoryCellyOracle(string celExpression)
    {
        List<string> expectedIds = QueryTestDataset.EvaluateOracle(celExpression);
        CelSqlQuery query = CelSqlQueryTranslator.Translate(celExpression, CelQueryDialects.PostgresJsonb, rootSource: "doc");

        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();

        await using var cmd = new NpgsqlCommand(query.ToSelectSql("docs", "id") + " ORDER BY id", conn);
        foreach (CelQueryParameter p in query.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name.TrimStart('@'), p.Value ?? DBNull.Value);
        }

        List<string> actualIds = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            actualIds.Add(reader.GetString(0));
        }

        Assert.Equal(expectedIds, actualIds);
    }
}
