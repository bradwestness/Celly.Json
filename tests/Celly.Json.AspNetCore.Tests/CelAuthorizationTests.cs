using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelAuthorizationTests
{
    [Fact]
    public async Task AddCelPolicy_AllowsAndDeniesCorrectly()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCellyJson();
        services.AddAuthorizationBuilder()
            .AddCelPolicy(
                "CanRefund",
                "user.authenticated && ('admin' in user.roles || (body.amount < 100 && user.claims['dept'] == 'support'))",
                parseJsonBody: true);

        await using ServiceProvider sp = services.BuildServiceProvider();
        IAuthorizationService auth = sp.GetRequiredService<IAuthorizationService>();

        DefaultHttpContext allowedCtx = HttpContextTestHelper.Create(
            jsonBody: """{"amount": 50}""",
            roles: ["support"],
            claims: [("dept", "support")]);
        AuthorizationResult res1 = await auth.AuthorizeAsync(allowedCtx.User, allowedCtx, "CanRefund");
        Assert.True(res1.Succeeded);

        DefaultHttpContext deniedCtx = HttpContextTestHelper.Create(
            jsonBody: """{"amount": 250}""",
            roles: ["support"],
            claims: [("dept", "support")]);
        AuthorizationResult res2 = await auth.AuthorizeAsync(deniedCtx.User, deniedCtx, "CanRefund");
        Assert.False(res2.Succeeded);

        DefaultHttpContext adminCtx = HttpContextTestHelper.Create(
            jsonBody: """{"amount": 5000}""",
            roles: ["admin"]);
        AuthorizationResult res3 = await auth.AuthorizeAsync(adminCtx.User, adminCtx, "CanRefund");
        Assert.True(res3.Succeeded);
    }
}
