using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Celly.Json;

/// <summary>
/// Shared internal lock-free-read, bounded LRU cache with non-blocking batched background eviction.
/// Used by <c>CelProgramCache</c> (<c>Celly.Json.AspNetCore</c>) and <c>CelQueryCache</c> (<c>Celly.Json.Query</c>).
/// </summary>
internal sealed class ConcurrentLruCache<TKey, TValue>
    where TKey : notnull
    where TValue : class
{
    private sealed class CacheEntry(TValue value, long lastAccess)
    {
        public TValue Value { get; } = value;
        public long LastAccess = lastAccess;
    }

    private readonly int _maxEntries;
    private readonly int _evictTarget;
    private readonly int _hardCap;
    private readonly ConcurrentDictionary<TKey, CacheEntry> _cache;
    private long _clock;
    private long _generation;
    private int _count;
    private int _evicting;

    public ConcurrentLruCache(int maxEntries, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        _maxEntries = maxEntries;
        _evictTarget = maxEntries >= 8 ? maxEntries - (maxEntries / 4) : maxEntries;
        _hardCap = maxEntries >= 8 ? maxEntries + (maxEntries / 2) : maxEntries + 4;
        _cache = comparer is null
            ? new ConcurrentDictionary<TKey, CacheEntry>()
            : new ConcurrentDictionary<TKey, CacheEntry>(comparer);
    }

    public int MaxEntries => _maxEntries;

    public int Count => Volatile.Read(ref _count);

    public bool TryGet(TKey key, [NotNullWhen(true)] out TValue? value)
    {
        if (_cache.TryGetValue(key, out CacheEntry? entry))
        {
            Volatile.Write(ref entry.LastAccess, Interlocked.Increment(ref _clock));
            value = entry.Value;
            return true;
        }

        value = null;
        return false;
    }

    public TValue Store(TKey key, TValue value)
    {
        if (Volatile.Read(ref _count) >= _hardCap)
        {
            ScheduleEviction();
            return value;
        }

        long now = Interlocked.Increment(ref _clock);
        var newEntry = new CacheEntry(value, now);
        CacheEntry stored = _cache.GetOrAdd(key, newEntry);
        if (ReferenceEquals(stored, newEntry))
        {
            if (Interlocked.Increment(ref _count) > _maxEntries)
            {
                ScheduleEviction();
            }

            return value;
        }

        Volatile.Write(ref stored.LastAccess, now);
        return stored.Value;
    }

    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        _cache.Clear();
        Volatile.Write(ref _count, 0);
    }

    private void ScheduleEviction()
    {
        if (Interlocked.CompareExchange(ref _evicting, 1, 0) == 0)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static cache => cache.EvictExcess(), this, preferLocal: false);
        }
    }

    internal void EvictExcess()
    {
        try
        {
            long gen = Volatile.Read(ref _generation);
            int countBefore = Volatile.Read(ref _count);
            if (countBefore <= _maxEntries)
            {
                return;
            }

            var snapshot = new List<(TKey Key, CacheEntry Entry, long LastAccess)>(Math.Max(1, countBefore));
            foreach (KeyValuePair<TKey, CacheEntry> kvp in _cache)
            {
                snapshot.Add((kvp.Key, kvp.Value, Volatile.Read(ref kvp.Value.LastAccess)));
            }

            int toRemove = snapshot.Count - _evictTarget;
            if (toRemove > 0)
            {
                snapshot.Sort(static (a, b) => a.LastAccess.CompareTo(b.LastAccess));
                int removed = 0;
                for (int i = 0; i < toRemove; i++)
                {
                    if (_cache.TryRemove(new KeyValuePair<TKey, CacheEntry>(snapshot[i].Key, snapshot[i].Entry)))
                    {
                        removed++;
                    }
                }

                if (removed > 0 && Volatile.Read(ref _generation) == gen)
                {
                    DecrementCountClamped(removed);
                }
            }
            else if (countBefore > snapshot.Count && Volatile.Read(ref _generation) == gen)
            {
                // Reconcile any positive count drift caused by a concurrent Clear() racing with Store().
                DecrementCountClamped(countBefore - snapshot.Count);
            }
        }
        finally
        {
            Volatile.Write(ref _evicting, 0);
            if (Volatile.Read(ref _count) > _maxEntries)
            {
                ScheduleEviction();
            }
        }
    }

    private void DecrementCountClamped(int amount)
    {
        int current;
        int next;
        do
        {
            current = Volatile.Read(ref _count);
            next = Math.Max(0, current - amount);
        }
        while (Interlocked.CompareExchange(ref _count, next, current) != current);
    }
}
