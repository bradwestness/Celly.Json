using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace Celly.Json.AspNetCore.Tests;

public sealed class CelQueryBindersTests
{
    private static readonly ParameterInfo s_filterParam = typeof(CelQueryBindersTests)
        .GetMethod(nameof(DummyHandler), BindingFlags.NonPublic | BindingFlags.Static)!
        .GetParameters()[0];

    private static readonly ParameterInfo s_orderByParam = typeof(CelQueryBindersTests)
        .GetMethod(nameof(DummyHandler), BindingFlags.NonPublic | BindingFlags.Static)!
        .GetParameters()[1];

    private static readonly ParameterInfo s_customOrderByParam = typeof(CelQueryBindersTests)
        .GetMethod(nameof(DummyHandler), BindingFlags.NonPublic | BindingFlags.Static)!
        .GetParameters()[2];

    private static void DummyHandler(CelFilter filter, CelOrderBy orderBy, CelOrderBy sort)
    {
        _ = filter;
        _ = orderBy;
        _ = sort;
    }

    [Fact]
    public async Task CelFilter_BindAsync_ParsesValidChecksSchemaAndRejectsInvalid()
    {
        // Missing filter -> Empty
        var emptyCtx = new DefaultHttpContext();
        CelFilter? empty = await CelFilter.BindAsync(emptyCtx, s_filterParam);
        Assert.NotNull(empty);
        Assert.False(empty.HasValue);

        // Valid filter with schema-backed CelEnv in DI
        CelEnv schemaEnv = JsonSchemaEnv.Create("""{"type":"object","properties":{"age":{"type":"integer"}}}""");
        ServiceProvider services = new ServiceCollection().AddSingleton(schemaEnv).BuildServiceProvider();

        var validCtx = new DefaultHttpContext { RequestServices = services };
        validCtx.Request.QueryString = new QueryString("?filter=age%20%3E%3D%2018");
        CelFilter? bound = await CelFilter.BindAsync(validCtx, s_filterParam);
        Assert.NotNull(bound);
        Assert.True(bound.HasValue);
        Assert.Equal("age >= 18", bound.Expression);
        Assert.NotNull(bound.Ast);

        // Type-check failure -> 400 BadHttpRequestException
        var badTypeCtx = new DefaultHttpContext { RequestServices = services };
        badTypeCtx.Request.QueryString = new QueryString("?filter=age%20%3D%3D%20'bad'");
        BadHttpRequestException typeEx = await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelFilter.BindAsync(badTypeCtx, s_filterParam).AsTask());
        Assert.Equal(StatusCodes.Status400BadRequest, typeEx.StatusCode);

        // Syntax error -> 400 BadHttpRequestException
        var syntaxCtx = new DefaultHttpContext { RequestServices = services };
        syntaxCtx.Request.QueryString = new QueryString("?filter=age%20%3E%3D");
        BadHttpRequestException syntaxEx = await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelFilter.BindAsync(syntaxCtx, s_filterParam).AsTask());
        Assert.Equal(StatusCodes.Status400BadRequest, syntaxEx.StatusCode);
    }

    [Fact]
    public async Task CelOrderBy_BindAsync_ParsesAip160ClausesAndRejectsInvalid()
    {
        var emptyCtx = new DefaultHttpContext();
        CelOrderBy? empty = await CelOrderBy.BindAsync(emptyCtx, s_orderByParam);
        Assert.NotNull(empty);
        Assert.False(empty.HasValue);
        Assert.Null(empty.RawExpression);

        // Supports order_by snake_case fallback as well as orderBy
        var snakeCtx = new DefaultHttpContext();
        snakeCtx.Request.QueryString = new QueryString("?order_by=total%20desc,%20user.age%20asc,%20name");
        CelOrderBy? bound = await CelOrderBy.BindAsync(snakeCtx, s_orderByParam);
        Assert.NotNull(bound);
        Assert.True(bound.HasValue);
        Assert.Equal("total desc, user.age asc, name", bound.RawExpression);
        Assert.Equal(3, bound.Clauses.Count);
        Assert.Equal("total", bound.Clauses[0].Expression);
        Assert.NotNull(bound.Clauses[0].Ast);
        Assert.True(bound.Clauses[0].Descending);
        Assert.Equal("user.age", bound.Clauses[1].Expression);
        Assert.False(bound.Clauses[1].Descending);
        Assert.Equal("name", bound.Clauses[2].Expression);
        Assert.False(bound.Clauses[2].Descending);

        // Fallback to ?orderBy= when parameter is named differently (e.g., sort)
        var fallbackCtx = new DefaultHttpContext();
        fallbackCtx.Request.QueryString = new QueryString("?orderBy=score%20desc");
        CelOrderBy? fallback = await CelOrderBy.BindAsync(fallbackCtx, s_customOrderByParam);
        Assert.NotNull(fallback);
        Assert.Single(fallback.Clauses);
        Assert.Equal("score", fallback.Clauses[0].Expression);
        Assert.True(fallback.Clauses[0].Descending);

        // Schema-backed CelEnv type-checking (valid and invalid)
        CelEnv schemaEnv = JsonSchemaEnv.Create("""{"type":"object","properties":{"age":{"type":"integer"}}}""");
        ServiceProvider services = new ServiceCollection().AddSingleton(schemaEnv).BuildServiceProvider();

        var validSchemaCtx = new DefaultHttpContext { RequestServices = services };
        validSchemaCtx.Request.QueryString = new QueryString("?orderBy=age%20desc");
        CelOrderBy? checkedOrder = await CelOrderBy.BindAsync(validSchemaCtx, s_orderByParam);
        Assert.NotNull(checkedOrder);
        Assert.Single(checkedOrder.Clauses);

        var badSchemaCtx = new DefaultHttpContext { RequestServices = services };
        badSchemaCtx.Request.QueryString = new QueryString("?orderBy=unknownField%20desc");
        await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelOrderBy.BindAsync(badSchemaCtx, s_orderByParam).AsTask());

        // Commas inside parens, brackets, braces, and quoted strings with escapes do not split clauses
        Assert.True(CelOrderBy.TryParse(
            "items[0], fn('a, \\'b\\'', {\"k\": 1}) desc",
            env: null,
            out CelOrderBy complexOrder,
            out string? complexErr));
        Assert.Null(complexErr);
        Assert.Equal(2, complexOrder.Clauses.Count);
        Assert.Equal("items[0]", complexOrder.Clauses[0].Expression);
        Assert.True(complexOrder.Clauses[1].Descending);

        // Empty leading clause -> 400
        var leadingEmptyCtx = new DefaultHttpContext();
        leadingEmptyCtx.Request.QueryString = new QueryString("?orderBy=,%20name");
        await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelOrderBy.BindAsync(leadingEmptyCtx, s_orderByParam).AsTask());

        // Empty trailing clause -> 400
        var emptyClauseCtx = new DefaultHttpContext();
        emptyClauseCtx.Request.QueryString = new QueryString("?orderBy=total%20desc,%20");
        await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelOrderBy.BindAsync(emptyClauseCtx, s_orderByParam).AsTask());

        // Syntax error -> 400
        var badSyntaxCtx = new DefaultHttpContext();
        badSyntaxCtx.Request.QueryString = new QueryString("?orderBy=total%20%3E%3D");
        await Assert.ThrowsAsync<BadHttpRequestException>(
            () => CelOrderBy.BindAsync(badSyntaxCtx, s_orderByParam).AsTask());
    }

    [Fact]
    public async Task CelProblemDetailsFilter_ConvertsCelErrorsTo400ProblemDetails()
    {
        var httpContext = new DefaultHttpContext();
        var ctx = new DefaultEndpointFilterInvocationContext(httpContext);

        // Pass-through on success
        object? ok = await CelProblemDetailsFilter.Instance.InvokeAsync(ctx, _ => ValueTask.FromResult<object?>("ok"));
        Assert.Equal("ok", ok);

        // Converts BadHttpRequestException(400) -> ProblemHttpResult(400)
        object? badReq = await CelProblemDetailsFilter.Instance.InvokeAsync(
            ctx,
            _ => ValueTask.FromException<object?>(new BadHttpRequestException("bad filter", StatusCodes.Status400BadRequest)));
        ProblemHttpResult badReqProblem = Assert.IsType<ProblemHttpResult>(badReq);
        Assert.Equal(StatusCodes.Status400BadRequest, badReqProblem.StatusCode);
        Assert.Equal("bad filter", badReqProblem.ProblemDetails.Detail);

        // Converts CelEvaluationException -> ProblemHttpResult(400)
        object? evalErr = await CelProblemDetailsFilter.Instance.InvokeAsync(
            ctx,
            _ => ValueTask.FromException<object?>(new CelEvaluationException("eval boom")));
        ProblemHttpResult evalProblem = Assert.IsType<ProblemHttpResult>(evalErr);
        Assert.Equal(StatusCodes.Status400BadRequest, evalProblem.StatusCode);
        Assert.Equal("eval boom", evalProblem.ProblemDetails.Detail);

        // Converts Celly.Json.Query.CelQueryTranslationException -> ProblemHttpResult(400)
        object? transErr = await CelProblemDetailsFilter.Instance.InvokeAsync(
            ctx,
            _ => ValueTask.FromException<object?>(new Celly.Json.Query.CelQueryTranslationException("disallowed field")));
        ProblemHttpResult transProblem = Assert.IsType<ProblemHttpResult>(transErr);
        Assert.Equal(StatusCodes.Status400BadRequest, transProblem.StatusCode);
        Assert.Equal("disallowed field", transProblem.ProblemDetails.Detail);

        // Verify WithCelProblemDetails extension methods on RouteHandlerBuilder and RouteGroupBuilder
        WebApplication app = WebApplication.CreateBuilder().Build();
        app.MapGet("/items", () => "ok").WithCelProblemDetails();
        app.MapGroup("/api").WithCelProblemDetails();
    }
}
