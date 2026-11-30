using System.Globalization;
using System.Linq.Expressions;
using BenchmarkDotNet.Attributes;
using Celly.Json.Query;

[MemoryDiagnoser]
public class QueryCacheBenchmarks
{
    private const int BatchSize = 256;

    private string[] _lowCardinality = null!;
    private string[] _mixedRealistic = null!;
    private string[] _highCardinality = null!;
    private int _highCursor;

    private CelQueryCache _sqlLowCache = null!;
    private CelQueryCache _sqlMixedCache = null!;
    private CelQueryCache _sqlHighCache = null!;
    private CelQueryCache _linqLowCache = null!;
    private CelQueryCache _linqMixedCache = null!;
    private CelQueryCache _linqHighCache = null!;

    public sealed class BenchmarkOrder
    {
        public string Tier { get; set; } = string.Empty;
        public int Age { get; set; }
        public bool Active { get; set; }
        public string ExternalId { get; set; } = string.Empty;
    }

    [GlobalSetup]
    public void Setup()
    {
        string[] presets = new string[32];
        for (int i = 0; i < presets.Length; i++)
        {
            presets[i] = string.Create(
                CultureInfo.InvariantCulture,
                $"tier in ['pro', 'enterprise'] && age >= {18 + (i % 20)} && active");
        }

        _lowCardinality = new string[BatchSize];
        for (int i = 0; i < BatchSize; i++)
        {
            _lowCardinality[i] = presets[i % presets.Length];
        }

        _mixedRealistic = new string[BatchSize];
        for (int i = 0; i < BatchSize; i++)
        {
            _mixedRealistic[i] = (i % 5 == 0)
                ? string.Create(CultureInfo.InvariantCulture, $"externalId == 'ord-{i:D6}' && active")
                : presets[i % presets.Length];
        }

        // Large pool (8,192 unique expressions) to guarantee continuous misses & LRU evictions past 1,024 cap
        _highCardinality = new string[8192];
        for (int i = 0; i < _highCardinality.Length; i++)
        {
            _highCardinality[i] = string.Create(
                CultureInfo.InvariantCulture,
                $"externalId == 'ord-{i:D6}' && age >= {18 + (i % 40)} && active");
        }

        _sqlLowCache = new CelQueryCache(1024);
        _sqlMixedCache = new CelQueryCache(1024);
        _sqlHighCache = new CelQueryCache(1024);
        _linqLowCache = new CelQueryCache(1024);
        _linqMixedCache = new CelQueryCache(1024);
        _linqHighCache = new CelQueryCache(1024);

        // Warm the low-cardinality and preset portion of mixed caches to reflect steady-state API traffic
        foreach (string expr in presets)
        {
            _ = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: _sqlLowCache);
            _ = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: _sqlMixedCache);
            _ = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(expr, cache: _linqLowCache);
            _ = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(expr, cache: _linqMixedCache);
        }
    }

    [Benchmark]
    public int Sql_LowCardinality_CacheDisabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            CelSqlQuery q = CelSqlQueryTranslator.Translate(_lowCardinality[i], CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: CelQueryCache.Disabled);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Sql_LowCardinality_CacheEnabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            CelSqlQuery q = CelSqlQueryTranslator.Translate(_lowCardinality[i], CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: _sqlLowCache);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Sql_Mixed80_20_CacheDisabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            CelSqlQuery q = CelSqlQueryTranslator.Translate(_mixedRealistic[i], CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: CelQueryCache.Disabled);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Sql_Mixed80_20_CacheEnabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            CelSqlQuery q = CelSqlQueryTranslator.Translate(_mixedRealistic[i], CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: _sqlMixedCache);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Sql_HighCardinality_CacheDisabled()
    {
        int total = 0;
        int offset = (_highCursor++ * BatchSize) & 8191;
        for (int i = 0; i < BatchSize; i++)
        {
            string expr = _highCardinality[(offset + i) & 8191];
            CelSqlQuery q = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: CelQueryCache.Disabled);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Sql_HighCardinality_CacheEnabled()
    {
        int total = 0;
        int offset = (_highCursor++ * BatchSize) & 8191;
        for (int i = 0; i < BatchSize; i++)
        {
            string expr = _highCardinality[(offset + i) & 8191];
            CelSqlQuery q = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: _sqlHighCache);
            total += q.WhereClause.Length;
        }

        return total;
    }

    [Benchmark]
    public int Linq_LowCardinality_CacheDisabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            Expression<Func<BenchmarkOrder, bool>> pred = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(_lowCardinality[i], cache: CelQueryCache.Disabled);
            total += pred.Parameters.Count;
        }

        return total;
    }

    [Benchmark]
    public int Linq_LowCardinality_CacheEnabled()
    {
        int total = 0;
        for (int i = 0; i < BatchSize; i++)
        {
            Expression<Func<BenchmarkOrder, bool>> pred = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(_lowCardinality[i], cache: _linqLowCache);
            total += pred.Parameters.Count;
        }

        return total;
    }

    [Benchmark]
    public int Linq_HighCardinality_CacheDisabled()
    {
        int total = 0;
        int offset = (_highCursor++ * BatchSize) & 8191;
        for (int i = 0; i < BatchSize; i++)
        {
            string expr = _highCardinality[(offset + i) & 8191];
            Expression<Func<BenchmarkOrder, bool>> pred = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(expr, cache: CelQueryCache.Disabled);
            total += pred.Parameters.Count;
        }

        return total;
    }

    [Benchmark]
    public int Linq_HighCardinality_CacheEnabled()
    {
        int total = 0;
        int offset = (_highCursor++ * BatchSize) & 8191;
        for (int i = 0; i < BatchSize; i++)
        {
            string expr = _highCardinality[(offset + i) & 8191];
            Expression<Func<BenchmarkOrder, bool>> pred = CelLinqExpressionTranslator.Translate<BenchmarkOrder>(expr, cache: _linqHighCache);
            total += pred.Parameters.Count;
        }

        return total;
    }
}
