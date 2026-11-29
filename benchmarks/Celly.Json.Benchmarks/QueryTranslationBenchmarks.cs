using BenchmarkDotNet.Attributes;
using Celly;
using Celly.Ast;
using Celly.Json.Query;

[MemoryDiagnoser]
public class QueryTranslationBenchmarks
{
    private const string Expression =
        "user.age >= 18 && user.active && 'admin' in user.roles && items.exists(i, i.price >= 50 && i.qty > 0)";

    private CelAbstractSyntax _ast = null!;

    [GlobalSetup]
    public void Setup()
    {
        _ast = CelEnv.Default.Parse(Expression).Ast!;
    }

    [Benchmark]
    public CelSqlQuery Translate_CosmosSql()
        => CelSqlQueryTranslator.Translate(_ast, CelQueryDialects.Cosmos, rootSource: "c");

    [Benchmark]
    public CelSqlQuery Translate_PostgresJsonb()
        => CelSqlQueryTranslator.Translate(_ast, CelQueryDialects.PostgresJsonb, rootSource: "doc");

    [Benchmark]
    public CelSqlQuery Translate_SqlServerJson()
        => CelSqlQueryTranslator.Translate(_ast, CelQueryDialects.SqlServer, rootSource: "doc");

    [Benchmark]
    public CelSqlQuery Translate_SqliteJson()
        => CelSqlQueryTranslator.Translate(_ast, CelQueryDialects.Sqlite, rootSource: "doc");

    [Benchmark]
    public string Translate_MongoFilterJson()
        => MongoFilterTranslator.Translate(_ast);

    [Benchmark]
    public CelSqlQuery EndToEnd_ParseAndCosmosSql()
        => CelSqlQueryTranslator.Translate(Expression, CelQueryDialects.Cosmos, rootSource: "c");
}
