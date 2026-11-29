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

    [Fact]
    public void MapComprehensions_WorkOnJsonElementAndJsonNodeObjects()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a": 1, "b": 2, "c": 3}""");
        var node = JsonNode.Parse("""{"a": 1, "b": 2, "c": 3}""")!.AsObject();

        CelProgram prog = CelEnv.Default.Compile("x.all(k, k in ['a', 'b', 'c']) && x.exists(k, k == 'b')");

        Assert.True(prog.Eval(new ValueActivation(new Dictionary<string, CelValue> { ["x"] = CelJsonValue.From(doc) })).AsBool());
        Assert.True(prog.Eval(new ValueActivation(new Dictionary<string, CelValue> { ["x"] = CelJsonValue.From(node) })).AsBool());
    }

    [Fact]
    public void ProgrammaticJsonNode_AllClrNumericAndPrimitiveTypes_ConvertCleanly()
    {
        var obj = new JsonObject
        {
            ["i8"] = JsonValue.Create((sbyte)-1),
            ["i16"] = JsonValue.Create((short)-2),
            ["i32"] = JsonValue.Create(-3),
            ["i64"] = JsonValue.Create(-4L),
            ["u8"] = JsonValue.Create((byte)1),
            ["u16"] = JsonValue.Create((ushort)2),
            ["u32"] = JsonValue.Create(3u),
            ["u64Small"] = JsonValue.Create(4UL),
            ["u64Big"] = JsonValue.Create(ulong.MaxValue),
            ["f32"] = JsonValue.Create(1.5f),
            ["f64"] = JsonValue.Create(2.5d),
            ["dec"] = JsonValue.Create(3.5m),
            ["bTrue"] = JsonValue.Create(true),
            ["bFalse"] = JsonValue.Create(false),
            ["str"] = JsonValue.Create("hello"),
            ["nil"] = null,
            ["arr"] = new JsonArray(JsonValue.Create(1), JsonValue.Create("two"), null),
        };

        CelProgram sumProg = CelEnv.Default.Compile("i8 + i16 + i32 + i64 + u8 + u16 + u32 + u64Small");
        Assert.Equal(0L, sumProg.EvalJson(obj).AsInt64());

        CelProgram floatProg = CelEnv.Default.Compile("f32 + f64 + dec == 7.5 && bTrue && !bFalse && str == 'hello' && nil == null");
        Assert.True(floatProg.EvalJsonBool(obj));

        CelProgram arrProg = CelEnv.Default.Compile("1 in arr && 'two' in arr && null in arr && !(99 in arr) && size(arr) == 3");
        Assert.True(arrProg.EvalJsonBool(obj));

        var uintOpts = new CelJsonOptions { NumberHandling = CelJsonNumberHandling.PreferInt64ThenUInt64ThenDouble };
        Assert.Equal(ulong.MaxValue, ((UintValue)CelEnv.Default.Compile("u64Big").EvalJson(obj, uintOpts)).Value);

        var dblOpts = new CelJsonOptions { NumberHandling = CelJsonNumberHandling.AlwaysDouble };
        Assert.True(CelEnv.Default.Compile("i32 == -3.0 && i64 == -4.0 && u32 == 3.0 && u64Small == 4.0 && u8 == 1.0 && i8 == -1.0 && i16 == -2.0 && u16 == 2.0").EvalJsonBool(obj, dblOpts));
    }

    [Fact]
    public void JsonNodeActivation_ResetCacheFallbackAndCaseInsensitive_Work()
    {
        var obj1 = new JsonObject
        {
            ["A"] = 1,
            ["B"] = 2,
            ["C"] = 3,
            ["D"] = 4,
            ["E"] = 5,
        };
        var obj2 = new JsonObject
        {
            ["A"] = 10,
            ["B"] = 20,
            ["C"] = 30,
            ["D"] = 40,
            ["E"] = 50,
        };

        var fallback = new ValueActivation(new Dictionary<string, CelValue> { ["bonus"] = IntValue.Of(100) });
        var opts = new CelJsonOptions { PropertyNameComparison = StringComparison.OrdinalIgnoreCase };
        var activation = new JsonNodeActivation(obj1, opts, fallback);

        CelProgram prog = CelEnv.Default.Compile("a + a + b + b + c + c + d + d + e + bonus");
        Assert.Equal(125L, prog.Eval(activation).AsInt64());

        activation.Reset(obj2);
        Assert.Equal(350L, prog.Eval(activation).AsInt64());
    }

    [Fact]
    public void JsonElementActivation_MultiSlotCacheAndFallback_Work()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a": 1, "b": 2, "c": 3, "d": 4, "e": 5}""");
        var fallback = new ValueActivation(new Dictionary<string, CelValue> { ["f"] = IntValue.Of(6) });
        var activation = new JsonElementActivation(doc.RootElement, fallback: fallback);

        CelProgram prog = CelEnv.Default.Compile("a + a + b + b + c + c + d + d + e + f");
        Assert.Equal(31L, prog.Eval(activation).AsInt64());
    }

    [Fact]
    public void JsonElementList_ContainsAndEquality_CoversAllPrimitiveKinds()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"arr": [null, true, false, 42, 3.5, "ok", {"k": 1}]}""");
        CelProgram prog = CelEnv.Default.Compile(
            "null in arr && true in arr && false in arr && 42 in arr && 3.5 in arr && 'ok' in arr && {'k': 1} in arr && !('nope' in arr)");
        Assert.True(prog.EvalJsonBool(doc));

        var dblOpts = new CelJsonOptions { NumberHandling = CelJsonNumberHandling.AlwaysDouble };
        Assert.True(CelEnv.Default.Compile("42.0 in arr && 42 in arr").EvalJsonBool(doc, dblOpts));
    }

    [Fact]
    public void JsonTypeAdapter_HandlesAllSupportedInputs()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"x": 1}""");
        var node = JsonNode.Parse("""{"x": 2}""")!;
        JsonTypeAdapter adapter = JsonTypeAdapter.Default;

        Assert.Equal(NullValue.Instance, adapter.NativeToValue(null));
        Assert.Same(BoolValue.True, adapter.NativeToValue(BoolValue.True));
        Assert.IsType<JsonElementObjectValue>(adapter.NativeToValue(doc));
        Assert.IsType<JsonElementObjectValue>(adapter.NativeToValue(doc.RootElement));
        Assert.IsType<JsonNodeObjectValue>(adapter.NativeToValue(node));
        Assert.Equal(99L, adapter.NativeToValue(99L).AsInt64());
    }

    [Fact]
    public void Detach_PreservesOptionalAndMapWrappedJsonElementsAfterDispose()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            EnableOptionalSyntax = true,
            Libraries = [OptionalsLibrary.Instance],
        });

        CelValue optRes = env.Compile("user.?roles").EvalJson(SampleJson);
        Assert.Equal("""["admin","editor"]""", optRes.ToJsonString());

        CelValue mapRes = env.Compile("{'u': user}").EvalJson(SampleJson);
        Assert.Contains("Alice", mapRes.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectEqualityMismatches_NonStringKeys_AndJsonNodeFormats_WorkCorrectly()
    {
        using JsonDocument doc1 = JsonDocument.Parse("""{"a": 1, "b": "hi"}""");
        using JsonDocument doc2 = JsonDocument.Parse("""{"a": 1, "b": "bye"}""");
        using JsonDocument doc3 = JsonDocument.Parse("""{"a": 1}""");
        using JsonDocument doc4 = JsonDocument.Parse("""{"a": 1, "c": "hi"}""");

        CelValue e1 = CelJsonValue.From(doc1);
        CelValue e2 = CelJsonValue.From(doc2);
        CelValue e3 = CelJsonValue.From(doc3);
        CelValue e4 = CelJsonValue.From(doc4);

        Assert.True(e1.EqualTo(e1));
        Assert.False(e1.EqualTo(e2));
        Assert.False(e1.EqualTo(e3));
        Assert.False(e1.EqualTo(e4));
        Assert.False(e1.EqualTo(IntValue.Of(1)));
        Assert.IsType<JsonElement>(e1.ToNative());
        Assert.Contains("\"a\"", e1.ToString(), StringComparison.Ordinal);

        var n1 = (JsonNodeObjectValue)CelJsonValue.From(JsonNode.Parse("""{"a": 1, "b": "hi"}""")!);
        var n2 = (JsonNodeObjectValue)CelJsonValue.From(JsonNode.Parse("""{"a": 1, "b": "bye"}""")!);
        var n3 = (JsonNodeObjectValue)CelJsonValue.From(JsonNode.Parse("""{"a": 1}""")!);
        var n4 = (JsonNodeObjectValue)CelJsonValue.From(JsonNode.Parse("""{"a": 1, "c": "hi"}""")!);

        Assert.True(n1.EqualTo(n1));
        Assert.False(n1.EqualTo(n2));
        Assert.False(n1.EqualTo(n3));
        Assert.False(n1.EqualTo(n4));
        Assert.False(n1.EqualTo(e2));
        Assert.False(n1.EqualTo(e3));
        Assert.False(n1.EqualTo(IntValue.Of(1)));
        Assert.Equal(2L, ((IntValue)n1.Size()).Value);
        Assert.IsType<JsonObject>(n1.ToNative());
        Assert.Contains("\"a\"", n1.ToString(), StringComparison.Ordinal);

        // Non-string keys on JSON objects
        Assert.Equal(BoolValue.False, ((JsonElementObjectValue)e1).Contains(IntValue.Of(1)));
        Assert.True(((JsonElementObjectValue)e1).Get(IntValue.Of(1)).IsError);
        Assert.Equal(BoolValue.False, n1.Contains(IntValue.Of(1)));
        Assert.True(n1.Get(IntValue.Of(1)).IsError);

        // MapFormats on JsonNodeObjectValue
        var fmtOpts = new CelJsonOptions
        {
            FieldFormats = new Dictionary<string, JsonStringFormat>
            {
                ["ts"] = JsonStringFormat.DateTime,
                ["dur"] = JsonStringFormat.Duration,
                ["raw"] = JsonStringFormat.Byte,
            },
        };
        var fmtNode = JsonNode.Parse("""{"ts": "2026-06-01T12:00:00Z", "dur": "60s", "raw": "AQID"}""")!.AsObject();
        CelValue fmtVal = CelJsonValue.From(fmtNode, fmtOpts);
        Assert.True(CelEnv.Default.Compile("x.ts + x.dur > timestamp('2026-01-01T00:00:00Z') && size(x.raw) == 3")
            .Eval(new ValueActivation(new Dictionary<string, CelValue> { ["x"] = fmtVal })).AsBool());

        // ListValue EqualTo mismatches, ToNative, ToString, and JsonSchemaTypeProvider struct construction
        using JsonDocument arrDoc1 = JsonDocument.Parse("[1, 2]");
        using JsonDocument arrDoc2 = JsonDocument.Parse("[1, 3]");
        using JsonDocument arrDoc3 = JsonDocument.Parse("[1]");
        var l1 = (JsonElementListValue)CelJsonValue.From(arrDoc1);
        var l2 = (JsonElementListValue)CelJsonValue.From(arrDoc2);
        var l3 = (JsonElementListValue)CelJsonValue.From(arrDoc3);

        Assert.True(l1.EqualTo(l1));
        Assert.False(l1.EqualTo(l2));
        Assert.False(l1.EqualTo(l3));
        Assert.False(l1.EqualTo(IntValue.Of(1)));
        Assert.IsType<JsonElement>(l1.ToNative());
        Assert.Equal("[1, 2]", l1.ToString());

        var nl1 = (JsonNodeListValue)CelJsonValue.From(JsonNode.Parse("[1, 2]")!);
        Assert.IsType<JsonArray>(nl1.ToNative());
        Assert.Contains("1", nl1.ToString(), StringComparison.Ordinal);

        var provider = JsonSchemaTypeProvider.FromJson("""{"type":"object","properties":{"a":{"type":"integer"}}}""");
        Assert.NotNull(provider.FindStructType("$root"));
        Assert.Null(provider.FindStructType("$missing"));
        Assert.False(provider.NewValue("$root", [new KeyValuePair<string, CelValue>("a", IntValue.Of(1))]).IsError);
        Assert.True(provider.NewValue("$missing", []).IsError);
    }
}
