using System.Text;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore.Tests;

public sealed class HttpContextActivationTests
{
    [Fact]
    public async Task CreateAsync_ExposesRequestUserAndRewoundBody()
    {
        const string json = """{"amount": 75, "items": [{"qty": 2}, {"qty": 3}]}""";
        DefaultHttpContext http = HttpContextTestHelper.Create(
            jsonBody: json,
            roles: ["support", "editor"],
            claims: [("dept", "support")]);

        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(http, parseJsonBody: true);

        CelProgram prog = CelEnv.Default.Compile(
            "request.method == 'POST' && request.path == '/orders/42' && request.headers['X-Tenant'] == 'acme' " +
            "&& request.query['page'] == '2' && request.route['id'] == '42' " +
            "&& user.authenticated && user.name == 'alice' && 'support' in user.roles && user.claims['dept'] == 'support' " +
            "&& body.amount < 100 && body.items.all(i, i.qty > 0)");

        Assert.True(prog.Eval(activation).AsBool());

        using var reader = new StreamReader(http.Request.Body, Encoding.UTF8, leaveOpen: true);
        string rewound = await reader.ReadToEndAsync();
        Assert.Equal(json, rewound);
    }

    [Fact]
    public async Task CreateAsync_RespectsMaxJsonBodyBytes()
    {
        DefaultHttpContext http = HttpContextTestHelper.Create(jsonBody: """{"big": "0123456789abcdef"}""");

        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(
            http,
            parseJsonBody: true,
            maxJsonBodyBytes: 8);

        CelProgram prog = CelEnv.Default.Compile("body == null");
        Assert.True(prog.Eval(activation).AsBool());
    }
}
