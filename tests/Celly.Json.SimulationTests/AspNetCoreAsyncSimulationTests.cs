using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Celly.Json.AspNetCore;
using Faultline;
using Faultline.AspNetCore;
using Faultline.Network;
using Faultline.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.SimulationTests;

public sealed class AspNetCoreAsyncSimulationTests
{
    private const string JsonRequestBody = """
        {
          "orderId": 42,
          "amount": 250.0,
          "currency": "USD",
          "customer": { "name": "Alice", "tier": "gold", "ssn": "123-45-6789" }
        }
        """;

    [Fact]
    public void HttpContextActivation_CreateAsync_SweepCancellationAndException_AlwaysRewindsBody()
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(JsonRequestBody);
        SimChunkedStream? bodyStream = null;
        DefaultHttpContext? httpContext = null;

        SimFaultSweepResult cancelSweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                bodyStream = new SimChunkedStream(sim, bodyBytes, chunkSize: 17);
                httpContext = CreateJsonContext(bodyStream, bodyBytes.Length, "Alice", "admin");
                using HttpContextActivation activation = await HttpContextActivation.CreateAsync(
                    httpContext,
                    parseJsonBody: true,
                    cancellationToken: ct);
                Assert.True(activation.TryFind("body", out _));
            },
            verifyCleanup: _ =>
            {
                Assert.NotNull(bodyStream);
                Assert.NotNull(httpContext);
                Assert.False(bodyStream.IsDisposed);
                Assert.True(httpContext.Request.Body.CanSeek);
                Assert.Equal(0L, httpContext.Request.Body.Position);
                bodyStream.Dispose();
            },
            seed: 61);

        Assert.True(cancelSweep.TestedPoints > 0);

        SimFaultSweepResult ioSweep = SimRunner.SweepException(
            scenario: async sim =>
            {
                bodyStream = new SimChunkedStream(sim, bodyBytes, chunkSize: 17);
                httpContext = CreateJsonContext(bodyStream, bodyBytes.Length, "Alice", "admin");
                using HttpContextActivation _ = await HttpContextActivation.CreateAsync(
                    httpContext,
                    parseJsonBody: true);
            },
            exceptionFactory: () => new IOException("simulated client reset mid-body"),
            verifyCleanup: _ =>
            {
                Assert.NotNull(bodyStream);
                Assert.NotNull(httpContext);
                Assert.False(bodyStream.IsDisposed);
                Assert.True(httpContext.Request.Body.CanSeek);
                Assert.Equal(0L, httpContext.Request.Body.Position);
                bodyStream.Dispose();
            },
            seed: 62);

        Assert.True(ioSweep.TestedPoints > 0);
    }

    [Fact]
    public void AspNetCore_FilterAuthorizationAndProjectedResult_ConcurrentLoad_IsDeterministic()
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(JsonRequestBody);
        string[] policies =
        [
            "user.authenticated && 'admin' in user.roles && body.amount >= 100.0",
            "user.authenticated && body.customer.tier == 'gold'",
            "request.method == 'POST' && body.orderId == 42",
            "user.name == 'Alice' && body.currency == 'USD'",
            "body.amount > 1000.0",
        ];

        (int Allowed, int Denied, int CacheCount) baseline = SimRunner.AssertDeterministic(
            seed: 808,
            async sim =>
            {
                var cache = new CelProgramCache(CelEnv.Default, maxEntries: 3);
                var options = new CellyJsonAspNetCoreOptions();
                var services = new ServiceCollection();
                services.AddSingleton<ICelProgramCache>(cache);
                services.AddSingleton(options);
                using ServiceProvider provider = services.BuildServiceProvider();

                var authHandler = new CelAuthorizationHandler(cache, options);
                SimHost host = sim.AddHost("aspnetcore-node");

                int allowed = 0;
                int denied = 0;

                var workers = new Task[4];
                for (int w = 0; w < workers.Length; w++)
                {
                    workers[w] = host.RunTaskAsync(async () =>
                    {
                        for (int i = 0; i < 6; i++)
                        {
                            string policyExpr = policies[sim.Random.NextInt(0, policies.Length)];
                            using var bodyStream = new SimChunkedStream(sim, bodyBytes, chunkSize: 23);
                            using var responseStream = new MemoryStream();

                            DefaultHttpContext ctx = CreateJsonContext(bodyStream, bodyBytes.Length, "Alice", "admin");
                            ctx.RequestServices = provider;
                            ctx.Response.Body = responseStream;

                            // 1. Authorization handler async path (use seekable MemoryStream so unrewritten
                            // AuthorizationHandler<T>.HandleAsync stays synchronous on SimSynchronizationContext).
                            using var authBody = new MemoryStream(bodyBytes, writable: false);
                            DefaultHttpContext authHttpCtx = CreateJsonContext(authBody, bodyBytes.Length, "Alice", "admin");
                            var requirement = new CelAuthorizationRequirement(policyExpr, parseJsonBody: true);
                            var authCtx = new AuthorizationHandlerContext([requirement], authHttpCtx.User, authHttpCtx);
                            await authHandler.HandleAsync(authCtx);
                            Assert.Equal(0L, authHttpCtx.Request.Body.Position);

                            // 2. Endpoint filter async path over chunked SimChunkedStream + projected JSON response.
                            var filter = new CelEndpointFilter(policyExpr, parseJsonBody: true);
                            var invocationCtx = new TestEndpointFilterInvocationContext(ctx);
                            object? filterResult = await filter.InvokeAsync(
                                invocationCtx,
                                _ =>
                                {
                                    Assert.Equal(0L, ctx.Request.Body.Position);
                                    using JsonDocument doc = JsonDocument.Parse(JsonRequestBody);
                                    IResult projected = Results.Extensions.CelProjectedJson(
                                        doc.RootElement,
                                        new CelJsonProjectionOptions
                                        {
                                            IncludePaths = ["orderId", "customer.name", "customer.ssn"],
                                            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "customer.ssn" },
                                        });
                                    return ValueTask.FromResult<object?>(projected);
                                });

                            if (authCtx.HasSucceeded)
                            {
                                allowed++;
                                IResult httpResult = Assert.IsAssignableFrom<IResult>(filterResult);
                                await httpResult.ExecuteAsync(ctx);
                                using JsonDocument resp = JsonDocument.Parse(responseStream.ToArray());
                                Assert.Equal(42, resp.RootElement.GetProperty("orderId").GetInt32());
                                Assert.Equal("[REDACTED]", resp.RootElement.GetProperty("customer").GetProperty("ssn").GetString());
                            }
                            else
                            {
                                denied++;
                                Assert.IsNotType<CelJsonProjectedHttpResult>(filterResult);
                            }
                        }
                    });
                }

                await Task.WhenAll(workers);
                await sim.WaitForQuiescenceAsync();

                Assert.InRange(cache.Count, 1, 3);
                return (allowed, denied, cache.Count);
            },
            runs: 3);

        Assert.Equal(24, baseline.Allowed + baseline.Denied);
        Assert.True(baseline.Allowed > 0);
        Assert.True(baseline.Denied > 0);
    }

    [Fact]
    public void FaultlineAspNetCore_KestrelTransport_DuplexNdjsonStreamingAndClientCrash()
    {
        CelProgram predicate = CelEnv.Default.Compile("active && score >= 50");
        var projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "tag", "secret"],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "secret" },
            OmitRedacted = true,
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["doubled"] = CelEnv.Default.Compile("score * 2"),
            },
        };

        string ndjson =
            "{\"id\":1,\"active\":true,\"score\":60,\"tag\":\"a\",\"secret\":\"s1\"}\n" +
            "{\"id\":2,\"active\":false,\"score\":90,\"tag\":\"b\",\"secret\":\"s2\"}\n" +
            "{\"id\":3,\"active\":true,\"score\":80,\"tag\":\"c\",\"secret\":\"s3\"}\n";
        byte[] wireBytes = Encoding.UTF8.GetBytes(ndjson);

        // 1. Multi-seed duplex NDJSON streaming over Faultline.AspNetCore SimConnectionListenerFactory.
        SimRunner.Explore(
            seedCount: 20,
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(1);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(4);

                SimHost serverHost = sim.AddHost("kestrel-stream");
                var services = new ServiceCollection();
                services.AddFaultlineTransport(serverHost);
                using ServiceProvider provider = services.BuildServiceProvider();

                IConnectionListenerFactory factory = provider.GetRequiredService<IConnectionListenerFactory>();
                await using IConnectionListener listener = await factory.BindAsync(new IPEndPoint(IPAddress.Loopback, 8080));

                Task<long> serverTask = serverHost.RunTaskAsync(async () =>
                {
                    await using ConnectionContext? conn = await listener.AcceptAsync();
                    Assert.NotNull(conn);

                    long written = await CelJsonStreaming.WriteNdjsonAsync(
                        conn.Transport.Output,
                        conn.Transport.Input,
                        predicate,
                        projection,
                        cancellationToken: conn.ConnectionClosed);

                    await conn.Transport.Output.CompleteAsync();
                    return written;
                });

                SimHost clientHost = sim.AddHost("ndjson-client");
                Task<string> clientTask = clientHost.RunTaskAsync(async () =>
                {
                    using SimStream stream = await clientHost.ConnectAsync("kestrel-stream", 8080);

                    int offset = 0;
                    while (offset < wireBytes.Length)
                    {
                        int chunk = Math.Min(sim.Random.NextInt(1, 16), wireBytes.Length - offset);
                        await stream.WriteAsync(wireBytes.AsMemory(offset, chunk));
                        offset += chunk;
                        await clientHost.DelayAsync(TimeSpan.FromMilliseconds(1));
                    }

                    using var reply = new MemoryStream();
                    byte[] buf = new byte[64];
                    int newlineCount = 0;
                    while (newlineCount < 2)
                    {
                        int read = await stream.ReadAsync(buf);
                        if (read == 0)
                        {
                            break;
                        }

                        reply.Write(buf, 0, read);
                        for (int i = 0; i < read; i++)
                        {
                            if (buf[i] == (byte)'\n')
                            {
                                newlineCount++;
                            }
                        }
                    }

                    return Encoding.UTF8.GetString(reply.ToArray());
                });

                await sim.AssertProgressAsync(
                    Task.WhenAll(serverTask, clientTask),
                    within: TimeSpan.FromSeconds(15),
                    description: "Kestrel transport NDJSON duplex pipeline must complete");

                Assert.Equal(2L, await serverTask);
                string[] lines = (await clientTask).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(2, lines.Length);
                using (JsonDocument d0 = JsonDocument.Parse(lines[0]))
                {
                    Assert.Equal(1, d0.RootElement.GetProperty("id").GetInt32());
                    Assert.Equal(120, d0.RootElement.GetProperty("doubled").GetInt32());
                    Assert.False(d0.RootElement.TryGetProperty("secret", out _));
                }

                using (JsonDocument d1 = JsonDocument.Parse(lines[1]))
                {
                    Assert.Equal(3, d1.RootElement.GetProperty("id").GetInt32());
                    Assert.Equal(160, d1.RootElement.GetProperty("doubled").GetInt32());
                }

                await listener.UnbindAsync();
            },
            startSeed: 900);

        // 2. Mid-stream client host Crash() (TCP RST) cleanly terminates server pipeline without hanging.
        var crashWorld = new SimWorld(new SimWorldOptions { Seed = 999 });
        crashWorld.Run(async sim =>
        {
            SimHost serverHost = sim.AddHost("kestrel-crash-srv");
            var services = new ServiceCollection();
            services.AddFaultlineTransport(serverHost);
            using ServiceProvider provider = services.BuildServiceProvider();

            IConnectionListenerFactory factory = provider.GetRequiredService<IConnectionListenerFactory>();
            await using IConnectionListener listener = await factory.BindAsync(new IPEndPoint(IPAddress.Loopback, 8081));

            bool serverExited = false;
            Exception? serverError = null;
            Task serverTask = serverHost.RunTaskAsync(async () =>
            {
                await using ConnectionContext? conn = await listener.AcceptAsync();
                Assert.NotNull(conn);
                try
                {
                    await CelJsonStreaming.WriteNdjsonAsync(
                        conn.Transport.Output,
                        conn.Transport.Input,
                        predicate,
                        projection,
                        cancellationToken: conn.ConnectionClosed);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
                {
                    serverError = ex;
                }
                finally
                {
                    serverExited = true;
                }
            });

            SimHost clientHost = sim.AddHost("crashing-client", async host =>
            {
                using SimStream stream = await host.ConnectAsync("kestrel-crash-srv", 8081);
                // Send one full line + a partial truncated second line, then stall until crashed.
                await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"id\":1,\"active\":true,\"score\":60,\"tag\":\"a\",\"secret\":\"s\"}\n{\"id\":2,\"active\":"));
                await host.DelayAsync(TimeSpan.FromMinutes(10));
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            clientHost.Crash();

            await sim.AssertProgressAsync(
                serverTask,
                within: TimeSpan.FromSeconds(5),
                description: "server NDJSON pipeline must terminate promptly after client crash (TCP RST)");

            Assert.True(serverExited);
            Assert.NotNull(serverError);
            await listener.UnbindAsync();
        });
    }

    private static DefaultHttpContext CreateJsonContext(Stream body, long contentLength, string userName, string role)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/orders";
        context.Request.ContentType = "application/json; charset=utf-8";
        context.Request.ContentLength = contentLength;
        context.Request.Body = body;

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role),
            ],
            authenticationType: "TestAuth");
        context.User = new ClaimsPrincipal(identity);
        return context;
    }

    private sealed class TestEndpointFilterInvocationContext(HttpContext httpContext) : EndpointFilterInvocationContext
    {
        public override HttpContext HttpContext { get; } = httpContext;

        public override IList<object?> Arguments { get; } = [];

        public override T GetArgument<T>(int index)
            => Arguments[index] is T typed ? typed : throw new InvalidOperationException($"Argument {index} is not of type {typeof(T).Name}.");
    }
}
