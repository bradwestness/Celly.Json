using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelCostLimitAndOpenApiTests
{
    private const string BoundedSchema = """
        {
          "type": "object",
          "properties": {
            "name": { "type": "string", "minLength": 1, "maxLength": 64 },
            "roles": {
              "type": "array",
              "minItems": 0,
              "maxItems": 10,
              "items": { "type": "string", "maxLength": 32 }
            }
          }
        }
        """;

    [Fact]
    public async Task CelCostLimitFilter_AllowsWithinBudgetAndRejectsOverBudgetBoundFilter()
    {
        var provider = JsonSchemaTypeProvider.FromJson(BoundedSchema);
        CelEnv env = JsonSchemaEnv.Create(BoundedSchema);

        long costRejections = 0;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == CellyAspNetCoreTelemetry.MeterName &&
                instrument.Name == "celly.aspnetcore.limit_rejections")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "celly.limit_type" && Equals(tag.Value, "cost_budget"))
                {
                    Interlocked.Add(ref costRejections, measurement);
                }
            }
        });
        meterListener.Start();

        var filter = new CelCostLimitFilter(maxCost: 80, costEstimator: provider.CostEstimator, env: env);

        Assert.True(CelFilter.TryParse("name == 'Alice'", env, out CelFilter cheap, out _));
        var cheapCtx = new DefaultEndpointFilterInvocationContext(HttpContextTestHelper.Create(), cheap);
        object? cheapResult = await filter.InvokeAsync(cheapCtx, _ => ValueTask.FromResult<object?>("ok"));
        Assert.Equal("ok", cheapResult);

        Assert.True(CelFilter.TryParse("roles.exists(r, r == 'admin') && name.startsWith('A')", env, out CelFilter expensive, out _));
        var expensiveCtx = new DefaultEndpointFilterInvocationContext(HttpContextTestHelper.Create(), expensive);
        object? expensiveResult = await filter.InvokeAsync(expensiveCtx, _ => ValueTask.FromResult<object?>("ok"));

        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(expensiveResult);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, problem.StatusCode);
        Assert.Equal((ulong)80, problem.ProblemDetails.Extensions["maxAllowedCost"]);
        Assert.True(Interlocked.Read(ref costRejections) >= 1);
    }

    [Fact]
    public async Task CelCostLimitFilter_HandlesUnboundedOrderByAndRawQueryString()
    {
        var provider = JsonSchemaTypeProvider.FromJson(BoundedSchema);
        CelEnv env = JsonSchemaEnv.Create(BoundedSchema);

        var services = new ServiceCollection()
            .AddSingleton(env)
            .AddSingleton(provider.CostEstimator)
            .BuildServiceProvider();

        // Unbounded (no schema bounds on CelEnv.Default)
        var unboundedFilter = new CelCostLimitFilter(maxCost: 100, rejectUnbounded: true);
        Assert.True(CelFilter.TryParse("items.exists(i, i.price > 10)", null, out CelFilter unboundedAst, out _));
        object? rejectedUnbounded = await unboundedFilter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(HttpContextTestHelper.Create(), unboundedAst),
            _ => ValueTask.FromResult<object?>("ok"));
        ProblemHttpResult unboundedProblem = Assert.IsType<ProblemHttpResult>(rejectedUnbounded);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, unboundedProblem.StatusCode);
        Assert.Equal(true, unboundedProblem.ProblemDetails.Extensions["isUnbounded"]);

        // Bound CelOrderBy over budget
        var tightFilter = new CelCostLimitFilter(maxCost: 1);
        Assert.True(CelOrderBy.TryParse("roles.exists(r, r == 'admin') desc", env, out CelOrderBy orderBy, out _));
        HttpContext diCtx = HttpContextTestHelper.Create();
        diCtx.RequestServices = services;
        object? orderRejected = await tightFilter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(diCtx, orderBy),
            _ => ValueTask.FromResult<object?>("ok"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.IsType<ProblemHttpResult>(orderRejected).StatusCode);

        // Raw query string: invalid CEL -> 400
        HttpContext badRawCtx = HttpContextTestHelper.Create();
        badRawCtx.Request.QueryString = new QueryString("?filter=name%20===");
        badRawCtx.RequestServices = services;
        object? badRawResult = await tightFilter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(badRawCtx),
            _ => ValueTask.FromResult<object?>("ok"));
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(badRawResult).StatusCode);

        // Raw query string: valid within budget
        HttpContext okRawCtx = HttpContextTestHelper.Create();
        okRawCtx.Request.QueryString = new QueryString("?filter=name%20==%20'Alice'");
        okRawCtx.RequestServices = services;
        var generousFilter = new CelCostLimitFilter(maxCost: 100);
        object? okRawResult = await generousFilter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(okRawCtx),
            _ => ValueTask.FromResult<object?>("ok"));
        Assert.Equal("ok", okRawResult);
    }

    [Fact]
    public void WithCelCostLimit_AndOpenApiParameterMetadata_AttachToMinimalApiEndpoints()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        using WebApplication app = builder.Build();

        app.MapGet("/orders", (CelFilter filter, CelOrderBy orderBy) => Results.Ok())
            .WithCelCostLimit(maxCost: 50);

        app.MapGroup("/api")
            .WithCelCostLimit(maxCost: 100)
            .MapGet("/items", (CelFilter filter) => Results.Ok());

        RouteEndpoint ordersEndpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/orders");

        List<CelQueryParameterMetadata> meta = ordersEndpoint.Metadata
            .OfType<CelQueryParameterMetadata>()
            .ToList();

        Assert.Equal(2, meta.Count);
        Assert.Contains(meta, m => m.ParameterName == "filter" && m.Kind == "filter" && m.SchemaType == "string");
        Assert.Contains(meta, m => m.ParameterName == "orderBy" && m.Kind == "orderBy" && m.SchemaType == "string");
    }

    private sealed class DefaultEndpointFilterInvocationContext(HttpContext httpContext, params object?[] arguments)
        : EndpointFilterInvocationContext
    {
        public override HttpContext HttpContext { get; } = httpContext;

        public override IList<object?> Arguments { get; } = new List<object?>(arguments);

        public override T GetArgument<T>(int index) => (T)Arguments[index]!;
    }
}
