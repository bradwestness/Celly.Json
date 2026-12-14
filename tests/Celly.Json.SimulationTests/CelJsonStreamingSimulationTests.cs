using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Faultline;
using Faultline.Network;
using Faultline.Testing;

namespace Celly.Json.SimulationTests;

public sealed class CelJsonStreamingSimulationTests
{
    private const string SampleNdjson = """
        {"id": 1, "active": true, "total": 120.5, "user": {"name": "Alice", "ssn": "111-11-1111"}}
        {"id": 2, "active": false, "total": 250.0, "user": {"name": "Bob", "ssn": "222-22-2222"}}
        {"id": 3, "active": true, "total": 40.0, "user": {"name": "Carol", "ssn": "333-33-3333"}}
        {"id": 4, "active": true, "total": 180.0, "user": {"name": "Dana", "ssn": "444-44-4444"}}
        """;

    private static readonly CelProgram s_predicate = CelEnv.Default.Compile("active && total >= 100.0");

    private static readonly CelJsonProjectionOptions s_projection = new()
    {
        IncludePaths = ["id", "user.name", "user.ssn"],
        RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
        ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
        {
            ["discounted"] = CelEnv.Default.Compile("double(total) * 0.9"),
        },
    };

    [Fact]
    public void AsyncEnumerable_FilterAndProject_SweepCancellation_DisposesEnumeratorAtEveryAwait()
    {
        using JsonDocument doc = JsonDocument.Parse("[" + string.Join(",", SampleNdjson.Split('\n')) + "]");
        bool enumeratorDisposed = false;

        SimFaultSweepResult filterSweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                enumeratorDisposed = false;
                await foreach (JsonElement _ in s_predicate.FilterJsonAsync(
                    DelayedElementsAsync(sim, doc.RootElement, () => enumeratorDisposed = true, ct),
                    cancellationToken: ct))
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(1), ct);
                }
            },
            verifyCleanup: _ => Assert.True(enumeratorDisposed),
            seed: 11);

        Assert.True(filterSweep.TestedPoints > 0);

        SimFaultSweepResult projectSweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                enumeratorDisposed = false;
                await foreach (JsonElement _ in s_predicate.FilterAndProjectJsonAsync(
                    DelayedElementsAsync(sim, doc.RootElement, () => enumeratorDisposed = true, ct),
                    s_projection,
                    cancellationToken: ct))
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(1), ct);
                }
            },
            verifyCleanup: _ => Assert.True(enumeratorDisposed),
            seed: 12);

        Assert.True(projectSweep.TestedPoints > 0);
    }

    [Fact]
    public void PipeReader_FilterAndProjectLines_SweepCancellation_AlwaysBalancesAdvanceTo()
    {
        byte[] payload = Encoding.UTF8.GetBytes(SampleNdjson + "\n");
        Pipe? activePipe = null;
        Task? producerTask = null;

        SimFaultSweepResult sweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                Pipe pipe = SimPipeScheduler.CreatePipe();
                activePipe = pipe;
                SimHost host = sim.AddHost("pipe-producer");
                producerTask = host.RunTaskAsync(async () =>
                {
                    for (int i = 0; i < payload.Length; i += 23)
                    {
                        int len = Math.Min(23, payload.Length - i);
                        await pipe.Writer.WriteAsync(payload.AsMemory(i, len));
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(2));
                    }

                    await pipe.Writer.CompleteAsync();
                });

                await foreach (JsonElement _ in s_predicate.FilterAndProjectJsonLinesAsync(
                    pipe.Reader,
                    s_projection,
                    cancellationToken: ct))
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(1), ct);
                }
            },
            verifyCleanup: async sim =>
            {
                Assert.NotNull(activePipe);
                // If AdvanceTo was missed on cancellation, TryRead throws InvalidOperationException.
                if (activePipe.Reader.TryRead(out ReadResult tail))
                {
                    activePipe.Reader.AdvanceTo(tail.Buffer.End);
                }

                await activePipe.Reader.CompleteAsync();
                if (producerTask is not null)
                {
                    await producerTask;
                }

                await sim.WaitForQuiescenceAsync();
            },
            seed: 21);

        Assert.True(sweep.TestedPoints > 0);
    }

    [Fact]
    public void PipeToPipe_WriteNdjsonAndJsonArray_SweepCancellation_AlwaysBalancesPipeState()
    {
        byte[] payload = Encoding.UTF8.GetBytes(SampleNdjson + "\n");

        foreach (bool asJsonArray in new[] { false, true })
        {
            Pipe? inPipe = null;
            Pipe? outPipe = null;
            Task? producerTask = null;

            SimFaultSweepResult sweep = SimRunner.SweepCancellation(
                scenario: async (sim, ct) =>
                {
                    inPipe = SimPipeScheduler.CreatePipe();
                    outPipe = SimPipeScheduler.CreatePipe();
                    SimHost host = sim.AddHost("ndjson-src");
                    Pipe localIn = inPipe;

                    producerTask = host.RunTaskAsync(async () =>
                    {
                        for (int i = 0; i < payload.Length; i += 29)
                        {
                            int len = Math.Min(29, payload.Length - i);
                            await localIn.Writer.WriteAsync(payload.AsMemory(i, len));
                            await sim.DelayAsync(TimeSpan.FromMilliseconds(2));
                        }

                        await localIn.Writer.CompleteAsync();
                    });

                    if (asJsonArray)
                    {
                        await CelJsonStreaming.WriteJsonArrayAsync(
                            outPipe.Writer,
                            inPipe.Reader,
                            s_predicate,
                            s_projection,
                            cancellationToken: ct);
                    }
                    else
                    {
                        await CelJsonStreaming.WriteNdjsonAsync(
                            outPipe.Writer,
                            inPipe.Reader,
                            s_predicate,
                            s_projection,
                            cancellationToken: ct);
                    }
                },
                verifyCleanup: async sim =>
                {
                    Assert.NotNull(inPipe);
                    Assert.NotNull(outPipe);

                    if (inPipe.Reader.TryRead(out ReadResult tail))
                    {
                        inPipe.Reader.AdvanceTo(tail.Buffer.End);
                    }

                    await inPipe.Reader.CompleteAsync();
                    await outPipe.Writer.CompleteAsync();
                    await outPipe.Reader.CompleteAsync();

                    if (producerTask is not null)
                    {
                        await producerTask;
                    }

                    await sim.WaitForQuiescenceAsync();
                },
                seed: asJsonArray ? 32UL : 31UL);

            Assert.True(sweep.TestedPoints > 0);
        }
    }

    [Fact]
    public void StreamOverloads_SweepCancellationAndException_NeverCloseCallerStreams()
    {
        using JsonDocument doc = JsonDocument.Parse("[" + string.Join(",", SampleNdjson.Split('\n')) + "]");
        MemoryStream? dst = null;

        SimFaultSweepResult cancelSweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                dst = new MemoryStream();
                await CelJsonStreaming.WriteNdjsonAsync(
                    dst,
                    DelayedElementsAsync(sim, doc.RootElement, static () => { }, ct),
                    s_predicate,
                    s_projection,
                    cancellationToken: ct);
            },
            verifyCleanup: _ =>
            {
                Assert.NotNull(dst);
                Assert.True(dst.CanWrite);
                dst.Dispose();
            },
            seed: 41);

        Assert.True(cancelSweep.TestedPoints > 0);

        SimFaultSweepResult ioFaultSweep = SimRunner.SweepException(
            scenario: async sim =>
            {
                dst = new MemoryStream();
                await CelJsonStreaming.WriteJsonArrayAsync(
                    dst,
                    DelayedElementsAsync(sim, doc.RootElement, static () => { }, CancellationToken.None),
                    s_predicate,
                    s_projection);
            },
            exceptionFactory: () => new IOException("simulated stream drop"),
            verifyCleanup: _ =>
            {
                Assert.NotNull(dst);
                Assert.True(dst.CanWrite);
                dst.Dispose();
            },
            seed: 42);

        Assert.True(ioFaultSweep.TestedPoints > 0);
    }

    [Fact]
    public void SimNetwork_ChaoticChunkedNdjsonPipeline_MultiSeed_MatchesOracleAndIsDeterministic()
    {
        (byte[] WireBytes, List<int> ExpectedIds) = BuildWorkload();

        SimRunner.Explore(
            seedCount: 30,
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(1);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(5);

                bool flushPerRecord = sim.Random.NextInt(0, 2) == 0;
                int flushThreshold = sim.Random.NextInt(16, 128);
                bool outputArray = sim.Random.NextInt(0, 2) == 0;

                (long WrittenCount, string OutputJson) = await RunNetworkPipelineAsync(
                    sim,
                    WireBytes,
                    flushPerRecord,
                    flushThreshold,
                    outputArray);

                Assert.Equal(ExpectedIds.Count, WrittenCount);
                VerifyProjectedOutput(OutputJson, ExpectedIds, outputArray);
            },
            startSeed: 500);

        string deterministicOutput = SimRunner.AssertDeterministic(
            seed: 777,
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(2);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(8);

                (_, string output) = await RunNetworkPipelineAsync(
                    sim,
                    WireBytes,
                    flushPerRecord: false,
                    flushThreshold: 48,
                    outputArray: false);
                return output;
            },
            runs: 3);

        VerifyProjectedOutput(deterministicOutput, ExpectedIds, outputArray: false);
    }

    private static async Task<(long Count, string Output)> RunNetworkPipelineAsync(
        SimWorld sim,
        byte[] wireBytes,
        bool flushPerRecord,
        int flushThreshold,
        bool outputArray)
    {
        SimHost processorHost = sim.AddHost("processor");
        SimHost producerHost = sim.AddHost("producer");
        using SimListener listener = processorHost.Listen(9000);

        var streamOpts = new CelJsonStreamOptions
        {
            FlushPerRecord = flushPerRecord,
            FlushThresholdBytes = flushThreshold,
        };

        Task<(long Count, string Output)> serverTask = processorHost.RunTaskAsync(async () =>
        {
            using SimStream inbound = await listener.AcceptAsync();
            Pipe inPipe = SimPipeScheduler.CreatePipe(pauseWriterThreshold: 128, resumeWriterThreshold: 64);
            Pipe outPipe = SimPipeScheduler.CreatePipe(pauseWriterThreshold: 128, resumeWriterThreshold: 64);

            Task pumpIn = processorHost.RunTaskAsync(async () =>
            {
                byte[] buf = new byte[32];
                int read;
                while ((read = await inbound.ReadAsync(buf)) > 0)
                {
                    await inPipe.Writer.WriteAsync(buf.AsMemory(0, read));
                }

                await inPipe.Writer.CompleteAsync();
            });

            Task<string> drainOut = processorHost.RunTaskAsync(async () =>
            {
                using var ms = new MemoryStream();
                while (true)
                {
                    ReadResult rr = await outPipe.Reader.ReadAsync();
                    foreach (ReadOnlyMemory<byte> seg in rr.Buffer)
                    {
                        ms.Write(seg.Span);
                    }

                    outPipe.Reader.AdvanceTo(rr.Buffer.End);
                    if (rr.IsCompleted)
                    {
                        break;
                    }
                }

                await outPipe.Reader.CompleteAsync();
                return Encoding.UTF8.GetString(ms.ToArray());
            });

            long count = outputArray
                ? await CelJsonStreaming.WriteJsonArrayAsync(outPipe.Writer, inPipe.Reader, s_predicate, s_projection, streamOpts)
                : await CelJsonStreaming.WriteNdjsonAsync(outPipe.Writer, inPipe.Reader, s_predicate, s_projection, streamOpts);
            await outPipe.Writer.CompleteAsync();
            await inPipe.Reader.CompleteAsync();
            await pumpIn;
            string output = await drainOut;
            return (count, output);
        });

        Task clientTask = producerHost.RunTaskAsync(async () =>
        {
            using SimStream outbound = await producerHost.ConnectAsync("processor", 9000);
            int offset = 0;
            while (offset < wireBytes.Length)
            {
                int chunk = Math.Min(sim.Random.NextInt(1, 20), wireBytes.Length - offset);
                await outbound.WriteAsync(wireBytes.AsMemory(offset, chunk));
                offset += chunk;
                if (sim.Random.NextInt(0, 4) == 0)
                {
                    await producerHost.DelayAsync(TimeSpan.FromMilliseconds(sim.Random.NextInt(1, 4)));
                }
            }
        });

        await sim.AssertProgressAsync(
            Task.WhenAll(serverTask, clientTask),
            within: TimeSpan.FromSeconds(30),
            description: "chunked NDJSON network streaming pipeline must finish without deadlock");

        return await serverTask;
    }

    private static (byte[] WireBytes, List<int> ExpectedIds) BuildWorkload()
    {
        var sb = new StringBuilder();
        var expected = new List<int>();
        for (int i = 1; i <= 15; i++)
        {
            if (i % 5 == 0)
            {
                sb.Append("   \r\n[1,2,3]\n");
            }

            bool active = i % 2 == 1;
            double total = 60.0 + (i * 15.0);
            string suffix = i == 15 ? string.Empty : (i % 2 == 0 ? "\r\n" : "\n");
            sb.Append(CultureInfo.InvariantCulture, $"{{\"id\":{i},\"active\":{(active ? "true" : "false")},\"total\":{total},\"user\":{{\"name\":\"用户-{i}🎉\",\"ssn\":\"000-00-{i:D4}\"}}}}");
            sb.Append(suffix);

            if (active && total >= 100.0)
            {
                expected.Add(i);
            }
        }

        byte[] bom = [0xEF, 0xBB, 0xBF];
        return ([.. bom, .. Encoding.UTF8.GetBytes(sb.ToString())], expected);
    }

    private static void VerifyProjectedOutput(string output, List<int> expectedIds, bool outputArray)
    {
        if (outputArray)
        {
            using JsonDocument doc = JsonDocument.Parse(output);
            List<int> actual = [];
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                Assert.Equal("[REDACTED]", item.GetProperty("user").GetProperty("ssn").GetString());
                Assert.False(item.TryGetProperty("total", out _));
                Assert.True(item.TryGetProperty("discounted", out _));
                actual.Add(item.GetProperty("id").GetInt32());
            }

            Assert.Equal(expectedIds, actual);
        }
        else
        {
            string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            List<int> actual = [];
            foreach (string line in lines)
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement item = doc.RootElement;
                Assert.Equal("[REDACTED]", item.GetProperty("user").GetProperty("ssn").GetString());
                Assert.False(item.TryGetProperty("total", out _));
                Assert.True(item.TryGetProperty("discounted", out _));
                actual.Add(item.GetProperty("id").GetInt32());
            }

            Assert.Equal(expectedIds, actual);
        }
    }

    private static async IAsyncEnumerable<JsonElement> DelayedElementsAsync(
        SimWorld sim,
        JsonElement array,
        Action onDispose,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            foreach (JsonElement item in array.EnumerateArray())
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(2), cancellationToken);
                yield return item;
            }
        }
        finally
        {
            onDispose();
        }
    }
}
