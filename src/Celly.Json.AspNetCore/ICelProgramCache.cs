using System.Collections.Concurrent;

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
/// Default bounded, thread-safe implementation of <see cref="ICelProgramCache"/>.
/// </summary>
public sealed class CelProgramCache : ICelProgramCache
{
    private readonly CelEnv _env;
    private readonly int _maxEntries;
    private readonly ConcurrentDictionary<string, CelProgram> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates a new <see cref="CelProgramCache"/> backed by <paramref name="env"/>.
    /// </summary>
    public CelProgramCache(CelEnv env, int maxEntries = 1024)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        _env = env;
        _maxEntries = maxEntries;
    }

    /// <inheritdoc />
    public CelProgram GetOrCompile(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        if (_cache.TryGetValue(expression, out CelProgram? existing))
        {
            return existing;
        }

        CelProgram compiled = _env.Compile(expression);
        if (_cache.Count < _maxEntries)
        {
            return _cache.GetOrAdd(expression, compiled);
        }

        return compiled;
    }
}
