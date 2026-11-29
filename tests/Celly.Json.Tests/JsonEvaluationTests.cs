using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Extensions;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json.Tests;

public sealed class JsonEvaluationTests
{
    private const string SampleJson = """
        {
          "user": {
            "id": 42,
            "name": "Alice",
            "active": true,
            "score": 98.5,
            "nickname": null,
            "roles": ["admin", "editor"],
            "tags": [10, 20, 30]
          },
          "items": [
            { "sku": "A1", "price": 15, "qty": 2 },
            { "sku": "B2", "price": 40, "qty": 1 },
            { "sku": "C3", "price": 5, "qty": 10 }
          ],
          "bigUint": 18446744073709551615
        }
        """;

    [Theory]
    [InlineData("user.id == 42", true)]
    [InlineData("user.name == 'Alice'", true)]
    [InlineData("user.active == true", true)]
    [InlineData("user.score > 98.0", true)]
    [InlineData("user.nickname == null", true)]
    [InlineData("has(user.name)", true)]
    [InlineData("has(user.missing)", false)]
    [InlineData("'admin' in user.roles", true)]
    [InlineData("'guest' in user.roles", false)]
    [InlineData("'id' in user", true)]
    [InlineData("'nope' in user", false)]
    [InlineData("size(user.roles) == 2", true)]
    [InlineData("size(user) == 7", true)]
    [InlineData("user.roles[0] == 'admin'", true)]
    [InlineData("user['name'] == 'Alice'", true)]
    [InlineData("user.tags == [10, 20, 30]", true)]
    [InlineData("[10, 20, 30] == user.tags", true)]
    [InlineData("([0] + user.tags) == [0, 10, 20, 30]", true)]
    [InlineData("(user.tags + [40]) == [10, 20, 30, 40]", true)]
    [InlineData("items.exists(i, i.sku == 'B2' && i.price == 40)", true)]
    [InlineData("items.all(i, i.qty > 0)", true)]
    [InlineData("items.filter(i, i.price >= 15).size() == 2", true)]
    [InlineData("items.map(i, i.price * i.qty) == [30, 40, 50]", true)]
    [InlineData("type(user) == map", true)]
    [InlineData("type(items) == list", true)]
    public void JsonElement_EvaluatesExpressions(string expression, bool expected)
    {
        using JsonDocument doc = JsonDocument.Parse(SampleJson);
        CelProgram program = CelEnv.Default.Compile(expression);

        CelValue result = program.EvalJson(doc);

        Assert.Equal(BoolValue.Of(expected), result);
    }

    [Theory]
    [InlineData("user.id == 42", true)]
    [InlineData("has(user.name) && !has(user.missing)", true)]
    [InlineData("'admin' in user.roles && size(user.roles) == 2", true)]
    [InlineData("items.filter(i, i.price >= 15).map(i, i.sku) == ['A1', 'B2']", true)]
    [InlineData("[0] + user.tags == [0, 10, 20, 30]", true)]
    public void JsonNode_EvaluatesExpressions(string expression, bool expected)
    {
        var root = JsonNode.Parse(SampleJson)!.AsObject();
        CelProgram program = CelEnv.Default.Compile(expression);

        CelValue result = program.EvalJson(root);

        Assert.Equal(BoolValue.Of(expected), result);
    }

    [Fact]
    public void OptionalSyntax_WorksOnJsonObjectsAndArrays()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            EnableOptionalSyntax = true,
            Libraries = [OptionalsLibrary.Instance],
        });

        using JsonDocument doc = JsonDocument.Parse(SampleJson);

        Assert.Equal("Alice", ((StringValue)env.Compile("user.?name.orValue('unknown')").EvalJson(doc)).Value);
        Assert.Equal("unknown", ((StringValue)env.Compile("user.?missing.orValue('unknown')").EvalJson(doc)).Value);
        Assert.Equal("admin", ((StringValue)env.Compile("user.roles[?0].orValue('none')").EvalJson(doc)).Value);
        Assert.Equal("none", ((StringValue)env.Compile("user.roles[?99].orValue('none')").EvalJson(doc)).Value);
    }

    [Fact]
    public void NumberHandling_ModesWorkAsExpected()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"i": 42, "d": 42.5, "u": 18446744073709551615}""");

        // Default: Int64IfWholeElseDouble
        CelProgram typeOfI = CelEnv.Default.Compile("type(i)");
        CelProgram typeOfD = CelEnv.Default.Compile("type(d)");
        CelProgram typeOfU = CelEnv.Default.Compile("type(u)");

        Assert.Equal("int", ((TypeValue)typeOfI.EvalJson(doc)).Value.Name);
        Assert.Equal("double", ((TypeValue)typeOfD.EvalJson(doc)).Value.Name);
        Assert.Equal("double", ((TypeValue)typeOfU.EvalJson(doc)).Value.Name);

        // PreferInt64ThenUInt64ThenDouble
        var uintOpts = new CelJsonOptions { NumberHandling = CelJsonNumberHandling.PreferInt64ThenUInt64ThenDouble };
        Assert.Equal("int", ((TypeValue)typeOfI.EvalJson(doc, uintOpts)).Value.Name);
        Assert.Equal("uint", ((TypeValue)typeOfU.EvalJson(doc, uintOpts)).Value.Name);
        Assert.Equal(ulong.MaxValue, ((UintValue)CelEnv.Default.Compile("u").EvalJson(doc, uintOpts)).Value);

        // AlwaysDouble
        var doubleOpts = new CelJsonOptions { NumberHandling = CelJsonNumberHandling.AlwaysDouble };
        Assert.Equal("double", ((TypeValue)typeOfI.EvalJson(doc, doubleOpts)).Value.Name);
        Assert.Equal(42.0, ((DoubleValue)CelEnv.Default.Compile("i").EvalJson(doc, doubleOpts)).Value);
    }

    [Fact]
    public void CaseInsensitivePropertyLookup_Works()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"UserName": "Bob"}""");
        var opts = new CelJsonOptions { PropertyNameComparison = StringComparison.OrdinalIgnoreCase };

        CelValue result = CelEnv.Default.Compile("username == 'Bob'").EvalJson(doc, opts);

        Assert.Equal(BoolValue.True, result);
    }

    [Fact]
    public void ReusableActivation_Reset_EvaluatesDifferentPayloads()
    {
        using JsonDocument doc1 = JsonDocument.Parse("""{"age": 25}""");
        using JsonDocument doc2 = JsonDocument.Parse("""{"age": 12}""");

        CelProgram program = CelEnv.Default.Compile("age >= 18");
        var activation = new JsonElementActivation(doc1.RootElement);

        Assert.Equal(BoolValue.True, program.Eval(activation));

        activation.Reset(doc2.RootElement);
        Assert.Equal(BoolValue.False, program.Eval(activation));
    }

    [Fact]
    public void JsonVariableActivation_WithFallback_Works()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"role": "admin"}""");
        var fallback = new ValueActivation(new Dictionary<string, CelValue>
        {
            ["requiredRole"] = StringValue.Of("admin"),
        });

        var activation = new JsonVariableActivation("payload", doc.RootElement, fallback: fallback);
        CelProgram program = CelEnv.Default.Compile("payload.role == requiredRole");

        Assert.Equal(BoolValue.True, program.Eval(activation));
    }

    [Fact]
    public void JsonTypeAdapter_WorksWithMapActivationAndCelEnv()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            Adapter = JsonTypeAdapter.Default,
        });

        using JsonDocument doc = JsonDocument.Parse(SampleJson);
        CelProgram program = env.Compile("payload.user.name == 'Alice' && extra == 7");

        CelValue result = program.Eval(new Dictionary<string, object?>
        {
            ["payload"] = doc.RootElement,
            ["extra"] = 7L,
        });

        Assert.Equal(BoolValue.True, result);
    }

    [Fact]
    public void EvalJson_StringAndUtf8_DetachesReturnedJsonValuesSafely()
    {
        CelProgram objProg = CelEnv.Default.Compile("user");
        CelProgram listProg = CelEnv.Default.Compile("items.filter(i, i.price >= 15)");

        // Both return values backed by JsonElement after the internal JsonDocument is disposed
        CelValue userFromString = objProg.EvalJson(SampleJson);
        CelValue itemsFromUtf8 = listProg.EvalJson(Encoding.UTF8.GetBytes(SampleJson));

        // Verify accessing properties after disposal does not throw ObjectDisposedException
        Assert.Contains("Alice", userFromString.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("""[{"sku":"A1","price":15,"qty":2},{"sku":"B2","price":40,"qty":1}]""", itemsFromUtf8.ToJsonString());
    }

    [Fact]
    public void CrossEquality_BetweenJsonElementAndJsonNodeAndMapValue()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a": 1, "b": "hi"}""");
        var node = JsonNode.Parse("""{"a": 1, "b": "hi"}""")!.AsObject();

        CelValue elemVal = CelJsonValue.From(doc);
        CelValue nodeVal = CelJsonValue.From(node);

        Assert.True(elemVal.EqualTo(nodeVal));
        Assert.True(nodeVal.EqualTo(elemVal));
        Assert.Equal(BoolValue.True, CelEnv.Default.Compile("x == {'a': 1, 'b': 'hi'}").Eval(
            new ValueActivation(new Dictionary<string, CelValue> { ["x"] = elemVal })));
        Assert.Equal(BoolValue.True, CelEnv.Default.Compile("x == {'a': 1, 'b': 'hi'}").Eval(
            new ValueActivation(new Dictionary<string, CelValue> { ["x"] = nodeVal })));
    }
}
