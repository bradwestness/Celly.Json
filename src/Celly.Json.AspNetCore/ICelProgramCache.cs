namespace Celly.Json.AspNetCore;

/// <summary>
/// Thread-safe cache of compiled <see cref="CelProgram"/> instances keyed by CEL expression text.
/// </summary>
public interface ICelProgramCache
{
    /// <summary>
    /// Returns a cached <see cref="CelProgram"/> for <paramref name="expression"/>,
    /// compiling and caching it on first use.
    /// </summary>
    CelProgram GetOrCompile(string expression);
}

/// <summary>
/// Default bounded, lock-free-read LRU implementation of <see cref="ICelProgramCache"/>
/// with non-blocking batched background eviction.
/// </summary>
public sealed class CelProgramCache : ICelProgramCache
{
    private readonly CelEnv _env;
    private readonly ConcurrentLruCache<string, CelProgram> _cache;

    /// <summary>
    /// Creates a new <see cref="CelProgramCache"/> backed by <paramref name="env"/>.
    /// </summary>
    public CelProgramCache(CelEnv env, int maxEntries = 1024)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
        _cache = new ConcurrentLruCache<string, CelProgram>(maxEntries, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the current number of cached programs.
    /// </summary>
    public int Count => _cache.Count;

    /// <inheritdoc />
    public CelProgram GetOrCompile(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        if (_cache.TryGet(expression, out CelProgram? existing))
        {
            CellyAspNetCoreTelemetry.RecordCacheLookup(hit: true);
            return existing;
        }

        CellyAspNetCoreTelemetry.RecordCacheLookup(hit: false);
        CelProgram compiled = _env.Compile(expression);
        return _cache.Store(expression, compiled);
    }
}
