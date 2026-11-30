using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Celly.Interpreter;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CellyAspNetCoreTelemetryTests
{
    [Fact]
    public async Task MeterAndActivitySource_RecordCacheEvaluationsDurationsAndLimitRejections()
    {
        var counters = new ConcurrentBag<(string Name, long Value, KeyValuePair<string, object?>[] Tags)>();
        var histograms = new ConcurrentBag<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        var activities = new ConcurrentBag<Activity>();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == CellyAspNetCoreTelemetry.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            counters.Add((instrument.Name, value, tags.ToArray())));
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            histograms.Add((instrument.Name, value, tags.ToArray())));
        meterListener.Start();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == CellyAspNetCoreTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        // 1. Cache miss + hit
        var cache = new CelProgramCache(CelEnv.Default);
        cache.GetOrCompile("user.authenticated");
        cache.GetOrCompile("user.authenticated");

        // 2. Authorization handler: allowed + denied
        var options = new CellyJsonAspNetCoreOptions();
        var handler = new CelAuthorizationHandler(cache, options);
        DefaultHttpContext httpAllowed = HttpContextTestHelper.Create(roles: ["admin"]);
        var reqAllow = new CelAuthorizationRequirement("'admin' in user.roles");
        await handler.HandleAsync(new AuthorizationHandlerContext([reqAllow], httpAllowed.User, httpAllowed));

        var reqDeny = new CelAuthorizationRequirement("'superadmin' in user.roles");
        await handler.HandleAsync(new AuthorizationHandlerContext([reqDeny], httpAllowed.User, httpAllowed));

        // 3. Endpoint filter: allowed + EvalLimits cost-budget rejection
        var services = new ServiceCollection();
        services.AddSingleton<ICelProgramCache>(cache);
        services.AddSingleton(new CellyJsonAspNetCoreOptions
        {
            EvalLimits = new EvalLimits { MaxIterations = 1 },
        });
        ServiceProvider provider = services.BuildServiceProvider();

        DefaultHttpContext httpFilter = HttpContextTestHelper.Create(roles: ["admin"]);
        httpFilter.RequestServices = provider;

        var filter = new CelEndpointFilter(
            "[1, 2, 3, 4, 5].exists(x, [1, 2, 3, 4, 5].exists(y, x + y == 99))",
            parseJsonBody: false);
        var filterCtx = new DefaultEndpointFilterInvocationContext(httpFilter);
        await filter.InvokeAsync(filterCtx, _ => ValueTask.FromResult<object?>("ok"));

        // Verify cache metrics
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.program_cache.lookups" && HasTag(c.Tags, "celly.cache.result", "miss"));
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.program_cache.lookups" && HasTag(c.Tags, "celly.cache.result", "hit"));

        // Verify evaluation counters & histograms
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.evaluations" && HasTag(c.Tags, "celly.source", "authorization") && HasTag(c.Tags, "celly.outcome", "allowed"));
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.evaluations" && HasTag(c.Tags, "celly.source", "authorization") && HasTag(c.Tags, "celly.outcome", "denied"));
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.evaluations" && HasTag(c.Tags, "celly.source", "endpoint_filter") && HasTag(c.Tags, "celly.outcome", "error"));
        Assert.Contains(histograms, h => h.Name == "celly.aspnetcore.evaluation.duration" && h.Value >= 0);

        // Verify limit rejection counter
        Assert.Contains(counters, c => c.Name == "celly.aspnetcore.limit_rejections" && HasTag(c.Tags, "celly.source", "endpoint_filter") && HasTag(c.Tags, "celly.limit_type", "eval_limits"));

        // Verify ActivitySource spans
        Assert.Contains(activities, a => a.DisplayName == "celly.eval" && Equals(a.GetTagItem("celly.outcome"), "allowed"));
        Assert.Contains(activities, a => a.DisplayName == "celly.eval" && a.Status == ActivityStatusCode.Error);
    }

    private static bool HasTag(KeyValuePair<string, object?>[] tags, string key, string expected)
    {
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == key && Equals(tag.Value, expected))
            {
                return true;
            }
        }

        return false;
    }
}
