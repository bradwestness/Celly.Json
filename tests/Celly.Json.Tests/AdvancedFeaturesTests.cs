using System.Text;
using System.Text.Json;
using Celly.Checking;
using Celly.Parsing;
using Celly.Values;

namespace Celly.Json.Tests;

public sealed class AdvancedFeaturesTests
{
    private sealed record CustomerDto(int Id, string Name, bool Active, List<string> Roles);
    private sealed record InvoiceDto(CustomerDto Customer, double Total);

    [Fact]
    public void JsonLibrary_ParseAndStringify_WorkInsideCelExpressions()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            Libraries = [JsonLibrary.Instance],
        });

        CelProgram parseProg = env.Compile("json.parse(rawBody).user.id == 42 && json.parse(rawBody).user.name == 'Alice'");
        using JsonDocument doc = JsonDocument.Parse("""{"rawBody": "{\"user\": {\"id\": 42, \"name\": \"Alice\"}}"}""");
        Assert.True(parseProg.EvalJsonBool(doc));

        CelProgram stringifyProg = env.Compile("json.stringify({'a': 1, 'b': [true, 'hi']})");
        Assert.Equal("""{"a":1,"b":[true,"hi"]}""", stringifyProg.Eval().AsString());

        // Invalid JSON returns a CEL ErrorValue (caught cleanly by CEL error handling)
        CelValue err = env.Compile("json.parse('{not valid}')").Eval();
        Assert.True(err.IsError);
    }

    [Fact]
    public void JsonSchemaEnv_CreateFromDotNetType_ChecksAndEvaluates()
    {
        CelEnv env = JsonSchemaEnv.Create<InvoiceDto>();

        ParseResult valid = env.Parse("customer.active && customer.id == 7 && total >= 100.0 && 'vip' in customer.roles");
        CheckResult validCheck = env.Check(valid.Ast!);
        Assert.False(validCheck.HasErrors, string.Join("; ", validCheck.Issues));

        // Typos and type mismatches caught at compile time from C# DTO!
        Assert.True(env.Check(env.Parse("customer.nonExistent == 1").Ast!).HasErrors);
        Assert.True(env.Check(env.Parse("customer.id == 'seven'").Ast!).HasErrors);

        string json = JsonSerializer.Serialize(
            new InvoiceDto(new CustomerDto(7, "Ada", true, ["vip", "beta"]), 149.99),
            JsonSerializerOptions.Web);

        Assert.True(env.Program(valid.Ast!).EvalJsonBool(json));
    }

    [Fact]
    public void JsonSchemaEnv_CreateForVariableFromDotNetType_Works()
    {
        CelEnv env = JsonSchemaEnv.CreateForVariable<InvoiceDto>("inv");

        ParseResult valid = env.Parse("inv.customer.name == 'Ada' && inv.total > 50.0");
        CheckResult check = env.Check(valid.Ast!);
        Assert.False(check.HasErrors, string.Join("; ", check.Issues));

        Assert.True(env.Check(env.Parse("inv.customer.badField == 1").Ast!).HasErrors);

        string json = JsonSerializer.Serialize(
            new InvoiceDto(new CustomerDto(1, "Ada", true, []), 99.5),
            JsonSerializerOptions.Web);
        using JsonDocument doc = JsonDocument.Parse(json);

        var activation = new JsonVariableActivation("inv", doc.RootElement);
        Assert.True(env.Program(valid.Ast!).Eval(activation).AsBool());
    }

    [Fact]
    public void JsonSchemaCostEstimator_BoundsExpressionCostFromSchemaLimits()
    {
        const string boundedSchema = """
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "minLength": 1, "maxLength": 64 },
                "roles": {
                  "type": "array",
                  "minItems": 0,
                  "maxItems": 10,
                  "items": { "type": "string", "maxLength": 32 }
                }
              }
            }
            """;

        var provider = JsonSchemaTypeProvider.FromJson(boundedSchema);
        CelEnv env = JsonSchemaEnv.Create(boundedSchema);

        ParseResult parsed = env.Parse("roles.exists(r, r == 'admin') && name.startsWith('A')");
        Assert.False(env.Check(parsed.Ast!).HasErrors);

        CostEstimate boundedCost = env.EstimateCost(parsed.Ast!, provider.CostEstimator);
        Assert.False(boundedCost.IsUnbounded);
        Assert.True(boundedCost.Max > 0 && boundedCost.Max < 1_000);

        // Also test variable-prefixed estimator
        JsonSchemaCostEstimator prefixed = provider.CostEstimator.ForVariable("req");
        CelEnv varEnv = JsonSchemaEnv.CreateForVariable("req", boundedSchema);
        ParseResult varParsed = varEnv.Parse("req.roles.exists(r, r == 'admin')");
        Assert.False(varEnv.Check(varParsed.Ast!).HasErrors);
        CostEstimate varCost = varEnv.EstimateCost(varParsed.Ast!, prefixed);
        Assert.False(varCost.IsUnbounded);
    }

    [Fact]
    public void JsonSchemaFormats_MapDateTimeDurationAndByteToNativeCelTypes()
    {
        const string schema = """
            {
              "type": "object",
              "properties": {
                "createdAt": { "type": "string", "format": "date-time" },
                "ttl": { "type": "string", "format": "duration" },
                "payload": { "type": "string", "format": "byte" }
              }
            }
            """;

        var schemaOpts = new JsonSchemaOptions { MapFormats = true };
        var provider = JsonSchemaTypeProvider.FromJson(schema, schemaOptions: schemaOpts);
        CelEnv env = JsonSchemaEnv.Create(schema, schemaOptions: schemaOpts);
        CelJsonOptions evalOpts = provider.CreateJsonOptions();

        ParseResult parsed = env.Parse(
            "createdAt + ttl > timestamp('2026-01-01T00:00:00Z') && size(payload) == 3");
        CheckResult check = env.Check(parsed.Ast!);
        Assert.False(check.HasErrors, string.Join("; ", check.Issues));

        // Comparing formatted timestamp against plain string fails static check!
        Assert.True(env.Check(env.Parse("createdAt == '2026-01-01T00:00:00Z'").Ast!).HasErrors);

        using JsonDocument doc = JsonDocument.Parse("""
            {
              "createdAt": "2026-06-01T12:00:00Z",
              "ttl": "3600s",
              "payload": "AQID"
            }
            """);

        Assert.True(env.Program(parsed.Ast!).EvalJsonBool(doc, evalOpts));
    }

    [Fact]
    public void TypedEvalHelpers_AndBatchStreaming_WorkCleanly()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"n": 42, "d": 3.5, "s": "hello", "b": true}""");

        Assert.True(CelEnv.Default.Compile("b").EvalJsonBool(doc));
        Assert.Equal(42L, CelEnv.Default.Compile("n").EvalJsonInt64(doc));
        Assert.Equal(3.5, CelEnv.Default.Compile("d").EvalJsonDouble(doc));
        Assert.Equal("hello", CelEnv.Default.Compile("s").EvalJsonString(doc));

        // Error or wrong type throws CelEvaluationException
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("1 / 0 == 0").EvalJsonBool(doc));
        Assert.Throws<CelEvaluationException>(() => CelEnv.Default.Compile("n").EvalJsonBool(doc));

        // FilterJsonArray reuses a single activation across array items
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

        // FilterJsonLines streams NDJSON
        const string ndjson = """
            {"id": 10, "active": true, "score": 92}
            {"id": 11, "active": true, "score": 40}
            {"id": 12, "active": true, "score": 88}
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ndjson));
        List<int> streamIds = pred.FilterJsonLines(stream)
            .Select(e => e.GetProperty("id").GetInt32())
            .ToList();
        Assert.Equal([10, 12], streamIds);
    }
}
