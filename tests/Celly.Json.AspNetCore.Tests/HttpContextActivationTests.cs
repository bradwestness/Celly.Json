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
            "&& user.authenticated && user.name == 'alice' && 'support' in user.roles && size(user.roles) == 2 && user.roles[0] == 'support' && user.claims['dept'] == 'support' " +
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

    [Fact]
    public async Task SubCollections_SupportHasInSizeAndComprehensions()
    {
        DefaultHttpContext http = HttpContextTestHelper.Create(
            roles: ["admin"],
            claims: [("dept", "eng"), ("region", "us")]);

        var fallback = new Celly.Interpreter.ValueActivation(new Dictionary<string, Celly.Values.CelValue>
        {
            ["env"] = Celly.Values.StringValue.Of("prod"),
        });

        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(http, parseJsonBody: false, fallback: fallback);

        CelProgram prog = CelEnv.Default.Compile(
            "request.scheme == 'https' && request.host == 'api.example.com' && request.contentType == null " +
            "&& has(request.headers) && 'X-Tenant' in request.headers && size(request.headers) >= 1 && request.headers.exists(k, k == 'X-Tenant') " +
            "&& 'page' in request.query && size(request.query) == 2 && request.query.exists(k, k == 'sort') " +
            "&& 'id' in request.route && size(request.route) == 1 && request.route.exists(k, k == 'id') " +
            "&& user.authenticationType == 'Bearer' && 'dept' in user.claims && size(user.claims) >= 2 && user.claims.exists(k, k == 'region') " +
            "&& env == 'prod'");

        Assert.True(prog.Eval(activation).AsBool());
    }

    [Fact]
    public async Task TryReadJsonBodyAsync_HandlesNonJsonEmptyAndInvalidJson()
    {
        // Non-JSON content type
        DefaultHttpContext textCtx = HttpContextTestHelper.Create();
        textCtx.Request.ContentType = "text/plain";
        textCtx.Request.Body = new MemoryStream("hello"u8.ToArray());
        textCtx.Request.ContentLength = 5;
        Assert.Null(await HttpContextActivation.TryReadJsonBodyAsync(textCtx));

        // Invalid JSON
        DefaultHttpContext badJsonCtx = HttpContextTestHelper.Create(jsonBody: "{invalid");
        Assert.Null(await HttpContextActivation.TryReadJsonBodyAsync(badJsonCtx));

        // Empty body
        DefaultHttpContext emptyCtx = HttpContextTestHelper.Create();
        emptyCtx.Request.ContentType = "application/json";
        emptyCtx.Request.ContentLength = 0;
        Assert.Null(await HttpContextActivation.TryReadJsonBodyAsync(emptyCtx));
    }

    [Fact]
    public void IndexersUnauthenticatedUserAndMissingKeys_BehaveCleanly()
    {
        DefaultHttpContext anonHttp = HttpContextTestHelper.Create(userName: null);
        using var activation = new HttpContextActivation(anonHttp);

        CelProgram prog = CelEnv.Default.Compile(
            "!user.authenticated && user.name == null && user.authenticationType == null " +
            "&& has(user.name) && 'name' in user && request['method'] == 'POST' && has(request.method) && 'path' in request " +
            "&& !has(request.headers.Missing) && !has(request.query.missing) && !has(request.route.missing) && !has(user.claims.missing)");

        Assert.True(prog.Eval(activation).AsBool());
        Assert.True(CelEnv.Default.Compile("request.headers['Missing']").Eval(activation).IsError);
        Assert.True(CelEnv.Default.Compile("request.query['missing']").Eval(activation).IsError);
        Assert.True(CelEnv.Default.Compile("request.route['missing']").Eval(activation).IsError);
        Assert.True(CelEnv.Default.Compile("user.claims['missing']").Eval(activation).IsError);
    }
}
