using System.Text;
using Celly.Values;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelJsonHttpResultTests
{
    [Fact]
    public async Task ExecuteAsync_StreamsCelValueDirectlyToResponseBody()
    {
        CelValue val = CelEnv.Default.Compile("{'ok': true, 'count': 3, 'tags': ['a', 'b']}").Eval();
        IResult result = Results.Extensions.CelJson(val, StatusCodes.Status201Created);

        var http = new DefaultHttpContext();
        var responseStream = new MemoryStream();
        http.Response.Body = responseStream;

        await result.ExecuteAsync(http);

        Assert.Equal(StatusCodes.Status201Created, http.Response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", http.Response.ContentType);

        responseStream.Position = 0;
        string body = await new StreamReader(responseStream, Encoding.UTF8).ReadToEndAsync();
        Assert.Equal("""{"ok":true,"count":3,"tags":["a","b"]}""", body);
    }
}
