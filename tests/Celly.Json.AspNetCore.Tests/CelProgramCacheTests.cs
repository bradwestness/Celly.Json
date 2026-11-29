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
    public void GetOrCompile_RespectsMaxEntriesCap()
    {
        var cache = new CelProgramCache(CelEnv.Default, maxEntries: 1);
        CelProgram p1 = cache.GetOrCompile("1 + 1");
        CelProgram p2 = cache.GetOrCompile("2 + 2");
        CelProgram p2Again = cache.GetOrCompile("2 + 2");

        Assert.Same(p1, cache.GetOrCompile("1 + 1"));
        Assert.NotSame(p2, p2Again);
    }
}
