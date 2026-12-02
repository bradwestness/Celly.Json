using System.Security.Claims;
using System.Text;
using BenchmarkDotNet.Attributes;
using Celly;
using Celly.Json.AspNetCore;
using Celly.Values;
using Microsoft.AspNetCore.Http;

[MemoryDiagnoser]
public class AspNetCoreBenchmarks : IDisposable
{
    private DefaultHttpContext _headerOnlyContext = new();
    private DefaultHttpContext _jsonBodyContext = new();
    private byte[] _bodyBytes = [];
    private CelProgram _headerRoleProgram = CelEnv.Default.Compile("true");
    private CelProgram _bodyPolicyProgram = CelEnv.Default.Compile("true");
    private CelValue _sampleResponseValue = NullValue.Instance;
    private readonly MemoryStream _responseSink = new(256);

    [GlobalSetup]
    public void Setup()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "alice"),
            new Claim(ClaimTypes.Role, "viewer"),
            new Claim(ClaimTypes.Role, "editor"),
            new Claim(ClaimTypes.Role, "admin"),
            new Claim("dept", "engineering"),
        ], "Bearer"));

        _headerOnlyContext = new DefaultHttpContext
        {
            User = principal,
        };
        _headerOnlyContext.Request.Method = "POST";
        _headerOnlyContext.Request.Path = "/orders/42";
        _headerOnlyContext.Request.Headers["X-Tenant"] = "acme";

        _bodyBytes = Encoding.UTF8.GetBytes("""{"amount": 75, "currency": "USD", "items": [{"sku": "A1", "qty": 2}]}""");
        _jsonBodyContext = new DefaultHttpContext
        {
            User = principal,
        };
        _jsonBodyContext.Request.Method = "POST";
        _jsonBodyContext.Request.ContentType = "application/json";
        _jsonBodyContext.Request.ContentLength = _bodyBytes.Length;
        _jsonBodyContext.Request.Body = new MemoryStream(_bodyBytes, writable: false);

        _headerRoleProgram = CelEnv.Default.Compile("request.method == 'POST' && request.headers['X-Tenant'] == 'acme' && 'admin' in user.roles");
        _bodyPolicyProgram = CelEnv.Default.Compile("user.authenticated && body.amount < 100");
        _sampleResponseValue = CelEnv.Default.Compile("{'ok': true, 'count': 3, 'tags': ['a', 'b', 'c']}").Eval();
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _responseSink?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public CelValue HttpContext_HeaderAndRolePolicy()
    {
        using var activation = new HttpContextActivation(_headerOnlyContext);
        return _headerRoleProgram.Eval(activation);
    }

    [Benchmark]
    public async Task<CelValue> HttpContext_WithJsonBodyPolicy()
    {
        _jsonBodyContext.Request.Body.Position = 0;
        using HttpContextActivation activation = await HttpContextActivation.CreateAsync(_jsonBodyContext, parseJsonBody: true);
        return _bodyPolicyProgram.Eval(activation);
    }

    [Benchmark]
    public async Task CelJsonHttpResult_StreamToBodyWriter()
    {
        _responseSink.SetLength(0);
        var http = new DefaultHttpContext();
        http.Response.Body = _responseSink;
        IResult result = Results.Extensions.CelJson(_sampleResponseValue);
        await result.ExecuteAsync(http);
    }
}
