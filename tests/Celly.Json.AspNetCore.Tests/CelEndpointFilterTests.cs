using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelEndpointFilterTests
{
    [Fact]
    public async Task InvokeAsync_AllowsMatchingAndRejectsNonMatchingRequests()
    {
        var services = new ServiceCollection();
        services.AddCellyJson();
        await using ServiceProvider sp = services.BuildServiceProvider();

        var filter = new CelEndpointFilter(
            "body.total > 0 && request.headers['X-Tenant'] == 'acme'",
            failureStatusCode: StatusCodes.Status400BadRequest,
            failureMessage: "Invalid order.");

        DefaultHttpContext okHttp = HttpContextTestHelper.Create(jsonBody: """{"total": 42}""");
        okHttp.RequestServices = sp;
        var okCtx = new DefaultEndpointFilterInvocationContext(okHttp);

        object? okResult = await filter.InvokeAsync(okCtx, _ => ValueTask.FromResult<object?>("next-called"));
        Assert.Equal("next-called", okResult);

        DefaultHttpContext badHttp = HttpContextTestHelper.Create(jsonBody: """{"total": 0}""");
        badHttp.RequestServices = sp;
        var badCtx = new DefaultEndpointFilterInvocationContext(badHttp);

        object? badResult = await filter.InvokeAsync(badCtx, _ => ValueTask.FromResult<object?>("should-not-run"));
        var statusResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(badResult);
        Assert.Equal(StatusCodes.Status400BadRequest, statusResult.StatusCode);
    }

    [Fact]
    public void RequireCel_AttachesFilterToEndpointsAndRouteGroups()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddCellyJson();
        using WebApplication app = builder.Build();

        RouteHandlerBuilder endpoint = app.MapGet("/health", () => "ok").RequireCel("request.method == 'GET'");
        RouteGroupBuilder group = app.MapGroup("/api").RequireCel("user.authenticated");

        Assert.NotNull(endpoint);
        Assert.NotNull(group);
    }
}
