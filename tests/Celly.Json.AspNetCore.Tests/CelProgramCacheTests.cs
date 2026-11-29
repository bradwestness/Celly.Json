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
}
