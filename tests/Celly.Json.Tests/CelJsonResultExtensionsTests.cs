using System.Text;
using System.Text.Json;

namespace Celly.Json.Tests;

public sealed class CelJsonResultExtensionsTests
{
    [Fact]
    public void TypedEvalHelpers_ReturnExpectedClrValues()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"n": 42, "d": 3.5, "s": "hello", "b": true}""");

        Assert.True(CelEnv.Default.Compile("b").EvalJsonBool(doc));
        Assert.Equal(42L, CelEnv.Default.Compile("n").EvalJsonInt64(doc));
        Assert.Equal(3.5, CelEnv.Default.Compile("d").EvalJsonDouble(doc));
        Assert.Equal("hello", CelEnv.Default.Compile("s").EvalJsonString(doc));
    }

    [Fact]
    public void TypedEvalHelpers_ThrowOnErrorOrTypeMismatch()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"n": 42}""");

        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("1 / 0 == 0").EvalJsonBool(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("n").EvalJsonBool(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("1 / 0").EvalJsonInt64(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("'str'").EvalJsonInt64(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("1 / 0").EvalJsonDouble(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("'str'").EvalJsonDouble(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("1 / 0").EvalJsonString(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("n").EvalJsonString(doc));
        Assert.Equal(42.0, CelEnv.Default.Compile("n").EvalJsonDouble(doc));
        Assert.Equal(42L, CelEnv.Default.Compile("n").EvalJsonInt64(doc.RootElement));
        Assert.Equal("hello", CelEnv.Default.Compile("'hello'").EvalJsonString(doc.RootElement));
        Assert.True(CelEnv.Default.Compile("n == 42").EvalJsonBool(doc.RootElement, limits: new Celly.Interpreter.EvalLimits()));
    }

    [Fact]
    public void FilterJsonArray_ReusesActivationAcrossElements()
    {
        using JsonDocument arrDoc = JsonDocument.Parse("""
            [
              {"id": 1, "active": true, "score": 80},
              {"id": 2, "active": false, "score": 95},
              {"id": 3, "active": true, "score": 90}
            ]
            """);

        CelProgram pred = CelEnv.Default.Compile("active && score >= 85");
        List<int> matchedIds = pred.FilterJsonArray(arrDoc.RootElement)
            .Select(e => e.GetProperty("id").GetInt32())
            .ToList();

        Assert.Equal([3], matchedIds);
    }

    [Fact]
    public void FilterJsonLines_StreamsNdjsonAndReturnsDetachedMatches()
    {
        const string ndjson = """
            {"id": 10, "active": true, "score": 92}
            {"id": 11, "active": true, "score": 40}
            {"id": 12, "active": true, "score": 88}
            """;

        CelProgram pred = CelEnv.Default.Compile("active && score >= 85");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ndjson));
        List<int> streamIds = pred.FilterJsonLines(stream)
            .Select(e => e.GetProperty("id").GetInt32())
            .ToList();

        Assert.Equal([10, 12], streamIds);
    }
}
