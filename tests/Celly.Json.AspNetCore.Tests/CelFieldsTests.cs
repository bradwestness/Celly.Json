using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelFieldsTests
{
    private static readonly ParameterInfo FieldsParam =
        typeof(CelFieldsTests).GetMethod(nameof(SampleHandler), BindingFlags.NonPublic | BindingFlags.Static)!
            .GetParameters()[0];

    private static readonly ParameterInfo CustomParam =
        typeof(CelFieldsTests).GetMethod(nameof(CustomNamedHandler), BindingFlags.NonPublic | BindingFlags.Static)!
            .GetParameters()[0];

    private static void SampleHandler(CelFields fields) => _ = fields;
    private static void CustomNamedHandler(CelFields mask) => _ = mask;

    [Fact]
    public void TryParse_ValidatesAndDeduplicatesPaths()
    {
        Assert.True(CelFields.TryParse(null, out CelFields empty, out string? err));
        Assert.Null(err);
        Assert.False(empty.HasValue);
        Assert.Same(CelFields.Empty, empty);

        Assert.True(CelFields.TryParse("id, user.name, items.price, id", out CelFields parsed, out err));
        Assert.Null(err);
        Assert.True(parsed.HasValue);
        Assert.Equal(["id", "user.name", "items.price"], parsed.Paths);
    }

    [Theory]
    [InlineData("id,,name")]
    [InlineData(".id")]
    [InlineData("user.")]
    [InlineData("user..name")]
    [InlineData("user.first name")]
    public void TryParse_RejectsMalformedFieldMasks(string invalid)
    {
        Assert.False(CelFields.TryParse(invalid, out CelFields parsed, out string? error));
        Assert.False(parsed.HasValue);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task BindAsync_BindsQueryStringAndFallsBackToFields()
    {
        DefaultHttpContext ctx = HttpContextTestHelper.Create();
        ctx.Request.QueryString = new QueryString("?fields=id,user.name");
        CelFields? bound = await CelFields.BindAsync(ctx, FieldsParam);

        Assert.NotNull(bound);
        Assert.Equal(["id", "user.name"], bound.Paths);

        DefaultHttpContext fallbackCtx = HttpContextTestHelper.Create();
        fallbackCtx.Request.QueryString = new QueryString("?fields=id,status");
        CelFields? fallbackBound = await CelFields.BindAsync(fallbackCtx, CustomParam);
        Assert.NotNull(fallbackBound);
        Assert.Equal(["id", "status"], fallbackBound.Paths);

        DefaultHttpContext invalidCtx = HttpContextTestHelper.Create();
        invalidCtx.Request.QueryString = new QueryString("?fields=user..name");
        BadHttpRequestException ex = await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelFields.BindAsync(invalidCtx, FieldsParam).AsTask());
        Assert.Equal(StatusCodes.Status400BadRequest, ex.StatusCode);
    }

    [Fact]
    public void PopulateMetadata_AddsOpenApiQueryMetadata()
    {
        var builder = new TestEndpointBuilder();
        CelFields.PopulateMetadata(FieldsParam, builder);

        CelQueryParameterMetadata meta = Assert.Single(builder.Metadata.OfType<CelQueryParameterMetadata>());
        Assert.Equal("fields", meta.ParameterName);
        Assert.Equal("fields", meta.Kind);
        Assert.Equal("string", meta.SchemaType);
        Assert.False(meta.Required);
    }

    [Fact]
    public void IntersectAndExcept_FilterRequestedFieldsByAllowAndDenySets()
    {
        Assert.True(CelFields.TryParse("id,user.name,user.ssn,internal.secret", out CelFields fields, out _));

        CelFields intersected = fields.Intersect(new HashSet<string> { "id", "user" });
        Assert.Equal(["id", "user.name", "user.ssn"], intersected.Paths);

        CelFields afterDeny = intersected.Except(new HashSet<string> { "user.ssn" });
        Assert.Equal(["id", "user.name"], afterDeny.Paths);

        CelFields emptyIntersect = CelFields.Empty.Intersect(new HashSet<string> { "id", "name" });
        Assert.Equal(2, emptyIntersect.Paths.Count);
    }

    [Fact]
    public void ToProjectionOptionsForUser_RedactsUnlessUserHasUnredactedRole()
    {
        Assert.True(CelFields.TryParse("id,user.name,user.ssn", out CelFields fields, out _));
        var pii = new HashSet<string> { "user.ssn" };

        var standardUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "viewer")], "test"));
        CelJsonProjectionOptions viewerOpts = fields.ToProjectionOptionsForUser(standardUser, pii, ["admin"]);
        Assert.NotNull(viewerOpts.RedactPaths);

        var adminUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test"));
        CelJsonProjectionOptions adminOpts = fields.ToProjectionOptionsForUser(adminUser, pii, ["admin"]);
        Assert.Null(adminOpts.RedactPaths);
    }

    [Fact]
    public async Task CelJsonProjectedHttpResult_StreamsProjectedObjectAndArraySafelyAfterDocDisposal()
    {
        Assert.True(CelFields.TryParse("id,user.name,user.ssn", out CelFields fields, out _));
        var pii = new HashSet<string> { "user.ssn" };

        IResult objectResult;
        using (JsonDocument doc = JsonDocument.Parse("""{"id":1,"secret":"x","user":{"name":"Ada","ssn":"123-45-6789"}}"""))
        {
            objectResult = Results.Extensions.CelProjectedJson(doc.RootElement, fields, redactPaths: pii);
        }

        DefaultHttpContext objCtx = HttpContextTestHelper.Create();
        objCtx.Response.Body = new MemoryStream();
        await objectResult.ExecuteAsync(objCtx);

        Assert.Equal(StatusCodes.Status200OK, objCtx.Response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", objCtx.Response.ContentType);

        objCtx.Response.Body.Position = 0;
        using JsonDocument objOut = await JsonDocument.ParseAsync(objCtx.Response.Body);
        Assert.Equal(1, objOut.RootElement.GetProperty("id").GetInt32());
        Assert.False(objOut.RootElement.TryGetProperty("secret", out _));
        Assert.Equal("Ada", objOut.RootElement.GetProperty("user").GetProperty("name").GetString());
        Assert.Equal("[REDACTED]", objOut.RootElement.GetProperty("user").GetProperty("ssn").GetString());

        // Array projection
        IResult arrayResult;
        using (JsonDocument arrDoc = JsonDocument.Parse("""[{"id":1,"secret":"a"},{"id":2,"secret":"b"}]"""))
        {
            arrayResult = Results.Extensions.CelProjectedJson(
                arrDoc.RootElement,
                new CelJsonProjectionOptions { IncludePaths = ["id"] },
                statusCode: StatusCodes.Status201Created);
        }

        DefaultHttpContext arrCtx = HttpContextTestHelper.Create();
        arrCtx.Response.Body = new MemoryStream();
        await arrayResult.ExecuteAsync(arrCtx);

        Assert.Equal(StatusCodes.Status201Created, arrCtx.Response.StatusCode);
        arrCtx.Response.Body.Position = 0;
        using JsonDocument arrOut = await JsonDocument.ParseAsync(arrCtx.Response.Body);
        Assert.Equal(2, arrOut.RootElement.GetArrayLength());
        Assert.Equal(1, arrOut.RootElement[0].GetProperty("id").GetInt32());
        Assert.False(arrOut.RootElement[0].TryGetProperty("secret", out _));
    }

    [Fact]
    public void CelJsonProjectedHttpResult_ThrowsOnNonObjectOrArrayRoot()
    {
        using JsonDocument primitive = JsonDocument.Parse("42");
        Assert.Throws<ArgumentException>(() =>
            new CelJsonProjectedHttpResult(primitive.RootElement, new CelJsonProjectionOptions()));
    }

    private sealed class TestEndpointBuilder : EndpointBuilder
    {
        public override Endpoint Build() => throw new NotImplementedException();
    }
}
