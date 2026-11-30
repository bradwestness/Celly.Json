using System.Collections.Concurrent;

namespace Celly.Json.Tests;

public sealed class ConcurrentLruCacheTests
{
    [Fact]
    public void TryGetStoreClearAndBackgroundLruEviction_WorkCorrectly()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConcurrentLruCache<string, string>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConcurrentLruCache<string, string>(-1));

        var cache = new ConcurrentLruCache<string, string>(maxEntries: 2, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, cache.MaxEntries);
        Assert.False(cache.TryGet("a", out _));

        // EvictExcess when below capacity is a safe no-op
        cache.EvictExcess();

        Assert.Equal("v1", cache.Store("a", "v1"));
        Assert.Equal("v2", cache.Store("b", "v2"));
        Assert.True(cache.TryGet("A", out string? hit));
        Assert.Equal("v1", hit);

        // Existing key store returns existing canonical value
        Assert.Equal("v1", cache.Store("a", "v1-new"));

        // Inserting "c" triggers non-blocking eviction of "b"
        Assert.Equal("v3", cache.Store("c", "v3"));
        Assert.True(SpinWait.SpinUntil(() => cache.Count <= 2, TimeSpan.FromSeconds(5)));
        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("c", out _));
        Assert.False(cache.TryGet("b", out _));

        cache.Clear();
        Assert.Equal(0, cache.Count);
        cache.EvictExcess();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void BatchedHysteresisEviction_HandlesHighCardinalityBurstsAndHardCap()
    {
        var cache = new ConcurrentLruCache<int, string>(maxEntries: 16);
        for (int i = 0; i < 200; i++)
        {
            string returned = cache.Store(i, $"val-{i}");
            Assert.Equal($"val-{i}", returned);
        }

        Assert.True(SpinWait.SpinUntil(() => cache.Count <= 16, TimeSpan.FromSeconds(5)));
        Assert.InRange(cache.Count, 1, 16);
    }

    [Fact]
    public async Task ConcurrentStoreSameKey_ReturnsSingleCanonicalInstanceAndAccurateCount()
    {
        var cache = new ConcurrentLruCache<string, object>(maxEntries: 16);
        const int threadCount = 12;
        using var startGate = new ManualResetEventSlim(false);
        var results = new ConcurrentBag<object>();

        Task[] tasks = new Task[threadCount];
        for (int t = 0; t < threadCount; t++)
        {
            tasks[t] = Task.Run(() =>
            {
                startGate.Wait();
                results.Add(cache.Store("hot-key", new object()));
            });
        }

        startGate.Set();
        await Task.WhenAll(tasks);

        object first = results.First();
        Assert.All(results, r => Assert.Same(first, r));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task HeavyMultiThreadedStress_ReadsWritesEvictionsAndClears_NeverCorruptsState()
    {
        var cache = new ConcurrentLruCache<int, string>(maxEntries: 32);
        const int workerCount = 8;
        const int opsPerWorker = 1500;
        using var startGate = new ManualResetEventSlim(false);

        Task[] workers = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            int workerId = w;
            workers[w] = Task.Run(() =>
            {
                startGate.Wait();
                for (int i = 0; i < opsPerWorker; i++)
                {
                    // Mix of hot keys (0..15) and high-cardinality keys
                    int key = (i % 4 == 0) ? (i & 15) : ((workerId * opsPerWorker) + i);
                    if (!cache.TryGet(key, out string? existing))
                    {
                        string stored = cache.Store(key, $"v-{key}");
                        Assert.NotNull(stored);
                    }
                    else
                    {
                        Assert.Equal($"v-{key}", existing);
                    }

                    if (workerId == 0 && i % 250 == 0)
                    {
                        cache.Clear();
                    }

                    Assert.True(cache.Count >= 0, "Cache count must never become negative under concurrent Clear + EvictExcess.");
                }
            });
        }

        startGate.Set();
        await Task.WhenAll(workers);

        Assert.True(SpinWait.SpinUntil(() => cache.Count <= 32, TimeSpan.FromSeconds(5)));
        Assert.InRange(cache.Count, 0, 32);
    }
}
