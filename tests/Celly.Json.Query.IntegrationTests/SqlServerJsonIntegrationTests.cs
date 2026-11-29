using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Celly.Json.Query.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class SqlServerJsonIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var conn = new SqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();

        await using (var create = new SqlCommand("CREATE TABLE docs (id NVARCHAR(32) PRIMARY KEY, doc NVARCHAR(MAX) NOT NULL);", conn))
        {
            await create.ExecuteNonQueryAsync();
        }

        foreach ((string id, string json) in QueryTestDataset.SeedDocs)
        {
            await using var ins = new SqlCommand("INSERT INTO docs (id, doc) VALUES (@id, @doc);", conn);
            ins.Parameters.AddWithValue("@id", id);
            ins.Parameters.AddWithValue("@doc", json);
            await ins.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    [Theory]
    [MemberData(nameof(QueryTestDataset.Expressions), MemberType = typeof(QueryTestDataset))]
    public async Task SqlServerJson_MatchesInMemoryCellyOracle(string celExpression)
    {
        List<string> expectedIds = QueryTestDataset.EvaluateOracle(celExpression);
        CelSqlQuery query = CelSqlQueryTranslator.Translate(celExpression, CelQueryDialects.SqlServer, rootSource: "doc");

        await using var conn = new SqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();

        await using var cmd = new SqlCommand(query.ToSelectSql("docs", "id") + " ORDER BY id", conn);
        foreach (CelQueryParameter p in query.Parameters)
        {
            cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
        }

        List<string> actualIds = [];
        await using SqlDataReader reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            actualIds.Add(reader.GetString(0));
        }

        Assert.Equal(expectedIds, actualIds);
    }
}
