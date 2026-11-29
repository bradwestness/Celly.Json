using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Values;

namespace Celly.Json.Tests;

public sealed class CelJsonWriterTests
{
    [Fact]
    public void Primitives_SerializeToCanonicalJson()
    {
        Assert.Equal("null", NullValue.Instance.ToJsonString());
        Assert.Equal("true", BoolValue.True.ToJsonString());
        Assert.Equal("false", BoolValue.False.ToJsonString());
        Assert.Equal("-42", IntValue.Of(-42).ToJsonString());
        Assert.Equal("18446744073709551615", UintValue.Of(ulong.MaxValue).ToJsonString());
        Assert.Equal("3.5", DoubleValue.Of(3.5).ToJsonString());
        Assert.Equal("\"NaN\"", DoubleValue.Of(double.NaN).ToJsonString());
        Assert.Equal("\"Infinity\"", DoubleValue.Of(double.PositiveInfinity).ToJsonString());
        Assert.Equal("\"-Infinity\"", DoubleValue.Of(double.NegativeInfinity).ToJsonString());
        Assert.Equal("\"hello\"", StringValue.Of("hello").ToJsonString());
        Assert.Equal("\"AQID\"", BytesValue.Of([1, 2, 3]).ToJsonString());
    }

    [Fact]
    public void TimestampAndDuration_SerializeToCanonicalJson()
    {
        CelValue ts = TimestampValue.Of(1_700_000_000, 0);
        Assert.Equal("\"2023-11-14T22:13:20Z\"", ts.ToJsonString());

        Assert.Equal("\"5s\"", DurationValue.Of(5, 0).ToJsonString());
        Assert.Equal("\"1.5s\"", DurationValue.Of(1, 500_000_000).ToJsonString());
        Assert.Equal("\"-0.25s\"", DurationValue.Of(0, -250_000_000).ToJsonString());
        Assert.Equal("\"-10.000000001s\"", DurationValue.Of(-10, -1).ToJsonString());
    }

    [Fact]
    public void ListsMapsAndOptionals_SerializeCorrectly()
    {
        CelValue result = CelEnv.Default.Compile("{'a': [1, 2], 'b': {'nested': true}}").Eval();
        Assert.Equal("""{"a":[1,2],"b":{"nested":true}}""", result.ToJsonString());

        Assert.Equal("42", OptionalValue.OfValue(IntValue.Of(42)).ToJsonString());
        Assert.Equal("null", OptionalValue.None.ToJsonString());
    }

    [Fact]
    public void ToJsonNode_ProducesValidDom()
    {
        CelValue result = CelEnv.Default.Compile("{'name': 'Celly', 'nums': [1, 2, 3]}").Eval();
        JsonNode? node = result.ToJsonNode();

        Assert.NotNull(node);
        Assert.Equal("Celly", node["name"]!.GetValue<string>());
        Assert.Equal(3, node["nums"]!.AsArray().Count);
    }

    [Fact]
    public void ErrorValue_ThrowsOnJsonSerialization()
    {
        CelValue err = ErrorValue.DivideByZero();

        Assert.Throws<InvalidOperationException>(() => err.ToJsonString());
        Assert.Throws<InvalidOperationException>(() => err.ToJsonNode());
    }
}
