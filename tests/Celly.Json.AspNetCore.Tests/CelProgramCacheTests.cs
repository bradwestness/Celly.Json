namespace Celly.Json.AspNetCore.Tests;

public sealed class CelProgramCacheTests
{
    [Fact]
    public void GetOrCompile_CachesAndReusesCompiledPrograms()
    {
        var cache = new CelProgramCache(CelEnv.Default, maxEntries: 16);
        CelProgram p1 = cache.GetOrCompile("1 + 2 == 3");
        CelProgram p2 = cache.GetOrCompile("1 + 2 == 3");

        Assert.Same(p1, p2);
    }

    [Fact]
    public void GetOrCompile_EvictsLeastRecentlyUsedWhenAtCapacity()
    {
        var cache = new CelProgramCache(CelEnv.Default, maxEntries: 2);
        CelProgram p1 = cache.GetOrCompile("1 + 1");
        CelProgram p2 = cache.GetOrCompile("2 + 2");

        // Touch p1 so p2 becomes least recently used
        Assert.Same(p1, cache.GetOrCompile("1 + 1"));

        // Inserting p3 triggers non-blocking background eviction of p2, retaining p1 and p3
        CelProgram p3 = cache.GetOrCompile("3 + 3");
        Assert.True(SpinWait.SpinUntil(() => cache.Count <= 2, TimeSpan.FromSeconds(5)));
        Assert.Same(p1, cache.GetOrCompile("1 + 1"));
        Assert.Same(p3, cache.GetOrCompile("3 + 3"));
        Assert.NotSame(p2, cache.GetOrCompile("2 + 2"));
    }
}
