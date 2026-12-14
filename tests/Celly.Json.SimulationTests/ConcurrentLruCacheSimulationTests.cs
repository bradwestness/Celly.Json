using Celly.Json.AspNetCore;
using Celly.Json.Query;
using Faultline;
using Faultline.Testing;

namespace Celly.Json.SimulationTests;

public sealed class ConcurrentLruCacheSimulationTests
{
    [Fact]
    public void ProductionAssemblies_AreInstrumentedByFaultlineRewriter()
    {
        SimWorld.AssertAssemblyRewritten<CelJsonStreamOptions>();
        SimWorld.AssertAssemblyRewritten<CelProgramCache>();
        SimWorld.AssertAssemblyRewritten<CelQueryCache>();
    }

    [Fact]
    public void ConcurrentLruCache_ExploreSchedules_StoreClearAndEvictionStayBoundedAndNeverStall()
    {
        SimScheduleExplorationResult result = SimRunner.ExploreSchedules(
            async sim =>
            {
                var cache = new ConcurrentLruCache<int, string>(maxEntries: 4);
                SimHost host = sim.AddHost("cache-node");

                Task writerA = host.RunTaskAsync(async () =>
                {
                    await sim.YieldAsync();
                    for (int i = 0; i < 6; i++)
                    {
                        cache.Store(i, $"a-{i}");
                        cache.TryGet(i, out _);
                    }
                });

                Task writerB = host.RunTaskAsync(async () =>
                {
                    await sim.YieldAsync();
                    for (int i = 4; i < 10; i++)
                    {
                        cache.Store(i, $"b-{i}");
                    }
                });

                Task clearer = host.RunTaskAsync(async () =>
                {
                    await sim.YieldAsync();
                    cache.Clear();
                    cache.Store(100, "after-clear");
                });

                await Task.WhenAll(writerA, writerB, clearer);
                await sim.WaitForQuiescenceAsync();

                Assert.InRange(cache.Count, 0, cache.MaxEntries);

                // Cache must remain operational and never wedge at hard cap.
                cache.Store(999, "sentinel");
                await sim.WaitForQuiescenceAsync();
                Assert.True(cache.TryGet(999, out string? sentinel));
                Assert.Equal("sentinel", sentinel);
                Assert.InRange(cache.Count, 1, cache.MaxEntries);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 7,
                Strategy = SimScheduleExplorationStrategy.Hybrid,
                MaxPreemptions = 2,
                MaxSchedules = 200,
                PctBugDepth = 3,
                BaseOptions = new SimWorldOptions
                {
                    RequiredRewrittenAssemblies = [typeof(CelJsonStreamOptions).Assembly],
                },
            });

        Assert.True(result.SchedulesExplored > 1);
    }

    [Fact]
    public void ConcurrentLruCache_MultiSeedStorm_IsBoundedAndDeterministic()
    {
        SimRunner.Explore(
            seedCount: 40,
            async sim =>
            {
                var cache = new ConcurrentLruCache<int, string>(maxEntries: 8);
                SimHost host = sim.AddHost("lru-storm");

                var workers = new Task[4];
                for (int w = 0; w < workers.Length; w++)
                {
                    int workerId = w;
                    workers[w] = host.RunTaskAsync(async () =>
                    {
                        for (int step = 0; step < 25; step++)
                        {
                            int op = sim.Random.NextInt(0, 10);
                            int key = sim.Random.NextInt(0, 20);
                            if (op < 5)
                            {
                                cache.Store(key, $"w{workerId}-s{step}");
                            }
                            else if (op < 9)
                            {
                                cache.TryGet(key, out _);
                            }
                            else
                            {
                                cache.Clear();
                            }

                            if (step % 3 == 0)
                            {
                                await sim.YieldAsync();
                            }
                        }
                    });
                }

                await Task.WhenAll(workers);
                await sim.WaitForQuiescenceAsync();

                Assert.InRange(cache.Count, 0, cache.MaxEntries);
            },
            startSeed: 100);

        int deterministicFinalCount = SimRunner.AssertDeterministic(
            seed: 42,
            async sim =>
            {
                var cache = new ConcurrentLruCache<int, string>(maxEntries: 8);
                SimHost host = sim.AddHost("det-lru");
                var tasks = new Task[3];
                for (int w = 0; w < tasks.Length; w++)
                {
                    tasks[w] = host.RunTaskAsync(async () =>
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            int k = sim.Random.NextInt(0, 16);
                            cache.Store(k, $"v-{k}");
                            cache.TryGet(k, out _);
                            if (i % 4 == 0)
                            {
                                await sim.YieldAsync();
                            }
                        }
                    });
                }

                await Task.WhenAll(tasks);
                await sim.WaitForQuiescenceAsync();
                return cache.Count;
            },
            runs: 3);

        Assert.InRange(deterministicFinalCount, 1, 8);
    }

    [Fact]
    public void CelProgramCache_And_CelQueryCache_UnderConcurrentLoad_MaintainAccountingAndDeterminism()
    {
        string[] expressions =
        [
            "status == 'paid'",
            "total >= 100",
            "active && total > 50",
            "tier == 'gold'",
            "score >= 80",
            "region == 'us'",
            "count > 0",
            "enabled == true",
            "price < 500",
            "priority == 1",
        ];

        (long Hits, long Misses, int ProgramCount, int QueryCount) baseline = SimRunner.AssertDeterministic(
            seed: 314,
            async sim =>
            {
                var programCache = new CelProgramCache(CelEnv.Default, maxEntries: 4);
                var queryCache = new CelQueryCache(maxEntries: 4);
                SimHost host = sim.AddHost("cache-api");

                var workers = new Task[4];
                for (int w = 0; w < workers.Length; w++)
                {
                    workers[w] = host.RunTaskAsync(async () =>
                    {
                        for (int i = 0; i < 15; i++)
                        {
                            string expr = expressions[sim.Random.NextInt(0, expressions.Length)];
                            CelProgram prog = programCache.GetOrCompile(expr);
                            Assert.NotNull(prog);

                            CelSqlQuery sql = CelSqlQueryTranslator.Translate(
                                expr,
                                CelQueryDialects.PostgresJsonb,
                                cache: queryCache);
                            Assert.False(string.IsNullOrEmpty(sql.WhereClause));

                            await sim.YieldAsync();
                        }
                    });
                }

                await Task.WhenAll(workers);
                await sim.WaitForQuiescenceAsync();

                Assert.Equal(60L, queryCache.Hits + queryCache.Misses);
                Assert.InRange(programCache.Count, 1, 4);
                Assert.InRange(queryCache.Count, 1, 4);
                return (queryCache.Hits, queryCache.Misses, programCache.Count, queryCache.Count);
            },
            runs: 3);

        Assert.Equal(60L, baseline.Hits + baseline.Misses);
    }
}
