using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Text.Json;

namespace Celly.Json.Query;

/// <summary>
/// Thread-safe, lock-free-read, bounded LRU cache with non-blocking background eviction for translated CEL queries
/// (<see cref="CelSqlQuery"/>, SQL <c>ORDER BY</c> clauses, MongoDB filter JSON, and LINQ
/// <see cref="Expression{TDelegate}"/> trees) in high-throughput APIs.
/// </summary>
public sealed class CelQueryCache
{
    private const string LinqAotMessage =
        "LINQ expression tree construction uses reflection to bind CLR properties and generic Enumerable methods.";

    private enum EntryKind : byte
    {
        Sql = 1,
        SqlOrderBy = 2,
        Mongo = 3,
        LinqPredicate = 4,
        LinqKeySelector = 5,
        SqlSelect = 6,
    }

    private readonly record struct CacheKey(
        EntryKind Kind,
        string Expression,
        object? Target,
        string RootSource,
        string? StripRootVariable,
        CelEnv? Env,
        CelQueryPolicy? Policy,
        object? Mapping);

    /// <summary>
    /// Shared process-wide bounded LRU cache (default capacity: <c>1024</c>) used automatically
    /// by <see cref="CelSqlQueryTranslator"/>, <see cref="MongoFilterTranslator"/>, and
    /// <see cref="CelLinqExpressionTranslator"/> when no explicit cache is provided.
    /// </summary>
    public static CelQueryCache Default { get; } = new(maxEntries: 1024);

    /// <summary>
    /// Sentinel no-op cache instance used to opt out of default query caching.
    /// </summary>
    public static CelQueryCache Disabled { get; } = new(maxEntries: 0, allowZero: true);

    private readonly ConcurrentLruCache<CacheKey, object>? _cache;
    private long _hits;
    private long _misses;

    /// <summary>
    /// Creates a new <see cref="CelQueryCache"/> with the specified maximum number of cached entries.
    /// </summary>
    public CelQueryCache(int maxEntries = 1024)
        : this(maxEntries, allowZero: false)
    {
    }

    private CelQueryCache(int maxEntries, bool allowZero)
    {
        if (allowZero && maxEntries == 0)
        {
            _cache = null;
            return;
        }

        _cache = new ConcurrentLruCache<CacheKey, object>(maxEntries);
    }

    /// <summary>
    /// Gets whether caching is enabled on this instance (<see langword="false"/> for <see cref="Disabled"/>).
    /// </summary>
    public bool IsEnabled => _cache is not null;

    /// <summary>
    /// Gets the maximum number of entries retained by this cache.
    /// </summary>
    public int MaxEntries => _cache?.MaxEntries ?? 0;

    /// <summary>
    /// Gets the current number of cached entries.
    /// </summary>
    public int Count => _cache?.Count ?? 0;

    /// <summary>
    /// Gets the total number of cache hits since creation or last <see cref="Clear"/>.
    /// </summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>
    /// Gets the total number of cache misses since creation or last <see cref="Clear"/>.
    /// </summary>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>
    /// Removes all entries from the cache and resets hit/miss counters.
    /// </summary>
    public void Clear()
    {
        _cache?.Clear();
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
    }

    /// <summary>
    /// Returns a cached <see cref="CelSqlQuery"/> for <paramref name="expression"/>, translating and caching it on first use.
    /// </summary>
    public CelSqlQuery GetOrTranslateSql(
        string expression,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);

        var key = new CacheKey(EntryKind.Sql, expression, dialect.Name, rootSource, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out CelSqlQuery? existing))
        {
            return existing;
        }

        CelSqlQuery translated = CelSqlQueryTranslator.TranslateCore(expression, dialect, env, rootSource, stripRootVariable, policy, mapping);
        return Store(key, translated);
    }

    /// <summary>
    /// Returns a cached SQL <c>ORDER BY</c> clause for <paramref name="orderBy"/>, translating and caching it on first use.
    /// </summary>
    public string GetOrTranslateOrderBy(
        string orderBy,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderBy);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);

        var key = new CacheKey(EntryKind.SqlOrderBy, orderBy, dialect.Name, rootSource, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out string? existing))
        {
            return existing;
        }

        string translated = CelSqlQueryTranslator.TranslateOrderByCore(orderBy, dialect, env, rootSource, stripRootVariable, policy, mapping);
        return Store(key, translated);
    }

    /// <summary>
    /// Returns a cached SQL <c>SELECT</c> projection list for <paramref name="fieldMask"/>, translating and caching it on first use.
    /// </summary>
    public string GetOrTranslateSelect(
        string fieldMask,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldMask);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);

        var key = new CacheKey(EntryKind.SqlSelect, fieldMask, dialect.Name, rootSource, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out string? existing))
        {
            return existing;
        }

        string translated = CelSqlSelectTranslator.TranslateCore(fieldMask, dialect, env, rootSource, stripRootVariable, policy, mapping);
        return Store(key, translated);
    }

    /// <summary>
    /// Returns a cached MongoDB Extended JSON filter string for <paramref name="expression"/>, translating and caching it on first use.
    /// </summary>
    public string GetOrTranslateMongo(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        JsonWriterOptions writerOptions = default,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        string formatKey = writerOptions.Indented ? "indented" : "compact";
        var key = new CacheKey(EntryKind.Mongo, expression, formatKey, string.Empty, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out string? existing))
        {
            return existing;
        }

        string translated = MongoFilterTranslator.TranslateCore(expression, env, stripRootVariable, writerOptions, policy, mapping);
        return Store(key, translated);
    }

    /// <summary>
    /// Returns a cached LINQ predicate <see cref="Expression{TDelegate}"/> for <typeparamref name="T"/>,
    /// translating and caching it on first use.
    /// </summary>
    [RequiresUnreferencedCode(LinqAotMessage)]
    [RequiresDynamicCode(LinqAotMessage)]
    public Expression<Func<T, bool>> GetOrTranslateLinq<T>(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        var key = new CacheKey(EntryKind.LinqPredicate, expression, typeof(T), string.Empty, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out Expression<Func<T, bool>>? existing))
        {
            return existing;
        }

        Expression<Func<T, bool>> translated = CelLinqExpressionTranslator.TranslateCore(expression, env, stripRootVariable, policy, mapping);
        return Store(key, translated);
    }

    /// <summary>
    /// Returns a cached LINQ key-selector <see cref="LambdaExpression"/> for <typeparamref name="T"/>,
    /// translating and caching it on first use.
    /// </summary>
    [RequiresUnreferencedCode(LinqAotMessage)]
    [RequiresDynamicCode(LinqAotMessage)]
    public LambdaExpression GetOrTranslateKeySelector<T>(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        var key = new CacheKey(EntryKind.LinqKeySelector, expression, typeof(T), string.Empty, stripRootVariable, env, policy, mapping);
        if (TryGet(key, out LambdaExpression? existing))
        {
            return existing;
        }

        LambdaExpression translated = CelLinqExpressionTranslator.TranslateKeySelectorCore(expression, env, stripRootVariable, policy, mapping);
        return Store(key, translated);
    }

    private bool TryGet<TValue>(CacheKey key, [NotNullWhen(true)] out TValue? value)
        where TValue : class
    {
        if (_cache is null)
        {
            value = null;
            return false;
        }

        if (_cache.TryGet(key, out object? entry))
        {
            Interlocked.Increment(ref _hits);
            value = (TValue)entry;
            return true;
        }

        Interlocked.Increment(ref _misses);
        value = null;
        return false;
    }

    private TValue Store<TValue>(CacheKey key, TValue value)
        where TValue : class
        => _cache is null ? value : (TValue)_cache.Store(key, value);
}
