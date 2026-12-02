using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Celly;
using Celly.Json;
using Celly.Values;

BenchmarkSwitcher.FromAssembly(typeof(JsonAdapterBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class JsonAdapterBenchmarks
{
    private JsonDocument _doc = JsonDocument.Parse("{}");
    private JsonObject _jsonObject = [];
    private CelProgram _policyProgram = CelEnv.Default.Compile("true");
    private CelProgram _comprehensionProgram = CelEnv.Default.Compile("true");
    private JsonElementActivation _reusableActivation;

    public JsonAdapterBenchmarks()
    {
        _reusableActivation = new JsonElementActivation(_doc.RootElement);
    }

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder();
        sb.Append("""
            {
              "user": {
                "id": 1001,
                "name": "Alice",
                "age": 32,
                "active": true,
                "roles": ["viewer", "editor", "admin"],
                "department": "engineering",
                "region": "us-west-2"
              },
              "metadata": {
            """);
        for (int i = 0; i < 40; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(CultureInfo.InvariantCulture, $"\"field_{i}\": \"value_for_metadata_field_{i}\"");
        }

        sb.Append("""
              },
              "items": [
            """);
        for (int i = 0; i < 100; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(CultureInfo.InvariantCulture, $"{{\"id\": {i}, \"sku\": \"SKU-{i:D4}\", \"price\": {(i * 7) % 100}, \"active\": {(i % 2 == 0 ? "true" : "false")}}}");
        }

        sb.Append("]}");

        string json = sb.ToString();
        _doc.Dispose();
        _doc = JsonDocument.Parse(json);
        _jsonObject = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidOperationException("Failed to parse JSON.");
        _reusableActivation = new JsonElementActivation(_doc.RootElement);

        _policyProgram = CelEnv.Default.Compile("user.age >= 18 && user.active && 'admin' in user.roles");
        _comprehensionProgram = CelEnv.Default.Compile("items.filter(i, i.price >= 50 && i.active).size()");
    }

    [GlobalCleanup]
    public void Cleanup() => _doc.Dispose();

    [Benchmark(Baseline = true)]
    public CelValue Policy_NaiveEagerDictionary()
    {
        Dictionary<string, object?> dict = ConvertObject(_doc.RootElement);
        return _policyProgram.Eval(dict);
    }

    [Benchmark]
    public CelValue Policy_CellyJson_EvalJson()
    {
        return _policyProgram.EvalJson(_doc);
    }

    [Benchmark]
    public CelValue Policy_CellyJson_ReusableActivation()
    {
        _reusableActivation.Reset(_doc.RootElement);
        return _policyProgram.Eval(_reusableActivation);
    }

    [Benchmark]
    public CelValue Policy_CellyJson_JsonObject()
    {
        return _policyProgram.EvalJson(_jsonObject);
    }

    [Benchmark]
    public CelValue Comprehension100_NaiveEagerDictionary()
    {
        Dictionary<string, object?> dict = ConvertObject(_doc.RootElement);
        return _comprehensionProgram.Eval(dict);
    }

    [Benchmark]
    public CelValue Comprehension100_CellyJson_ReusableActivation()
    {
        _reusableActivation.Reset(_doc.RootElement);
        return _comprehensionProgram.Eval(_reusableActivation);
    }

    private static object? ConvertEager(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ConvertObject(element),
        JsonValueKind.Array => ConvertArray(element),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out long l) ? l : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static Dictionary<string, object?> ConvertObject(JsonElement element)
    {
        var dict = new Dictionary<string, object?>();
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            dict[prop.Name] = ConvertEager(prop.Value);
        }

        return dict;
    }

    private static List<object?> ConvertArray(JsonElement element)
    {
        var list = new List<object?>(element.GetArrayLength());
        foreach (JsonElement item in element.EnumerateArray())
        {
            list.Add(ConvertEager(item));
        }

        return list;
    }
}
