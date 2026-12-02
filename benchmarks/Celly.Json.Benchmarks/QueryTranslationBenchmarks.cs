using System.Linq.Expressions;
using BenchmarkDotNet.Attributes;
using Celly;
using Celly.Ast;
using Celly.Json.Query;

[MemoryDiagnoser]
public class QueryTranslationBenchmarks
{
    private const string Expression =
        "user.age >= 18 && user.active && 'admin' in user.roles && items.exists(i, i.price >= 50 && i.qty > 0)";

    private CelAbstractSyntax _ast = CelEnv.Default.Parse(Expression).Ast
        ?? throw new InvalidOperationException("Failed to parse CEL expression.");

    public sealed class BenchmarkOrder
    {
        public BenchmarkUser User { get; set; } = new();
        public List<BenchmarkItem> Items { get; set; } = [];
    }

    public sealed class BenchmarkUser
    {
        public int Age { get; set; }
        public bool Active { get; set; }
        public List<string> Roles { get; set; } = [];
    }

    public sealed class BenchmarkItem
    {
        public decimal Price { get; set; }
        public int Qty { get; set; }
    }

    [GlobalSetup]
    public void Setup()
    {
        _ast = CelEnv.Default.Parse(Expression).Ast
            ?? throw new InvalidOperationException("Failed to parse CEL expression.");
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
    public Expression<Func<BenchmarkOrder, bool>> Translate_LinqExpression()
        => CelLinqExpressionTranslator.Translate<BenchmarkOrder>(_ast);

    [Benchmark]
    public CelSqlQuery EndToEnd_ParseAndCosmosSql()
        => CelSqlQueryTranslator.Translate(Expression, CelQueryDialects.Cosmos, rootSource: "c", cache: CelQueryCache.Disabled);
}
