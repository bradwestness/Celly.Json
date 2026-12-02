using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using Celly.Checking;
using Celly.Parsing;
using Celly.Values;

namespace Celly.Json.Tests;

internal sealed record AotCustomerDto(int Id, string Name, bool Active, IReadOnlyList<string> Roles);
internal sealed record AotInvoiceDto(AotCustomerDto Customer, double Total);
internal sealed record CustomerDto(int Id, string Name, bool Active, IReadOnlyList<string> Roles);
internal sealed record InvoiceDto(CustomerDto Customer, double Total);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AotInvoiceDto))]
[JsonSerializable(typeof(InvoiceDto))]
internal sealed partial class SchemaTestJsonContext : JsonSerializerContext;

public sealed class JsonSchemaTests
{
    private const string OrderSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "$defs": {
            "Address": {
              "type": "object",
              "properties": {
                "city": { "type": "string" },
                "zip": { "type": "string" }
              }
            },
            "LineItem": {
              "type": "object",
              "properties": {
                "sku": { "type": "string" },
                "price": { "type": "integer" },
                "qty": { "type": "integer" }
              }
            }
          },
          "properties": {
            "user": {
              "type": "object",
              "properties": {
                "id": { "type": "integer" },
                "name": { "type": "string" },
                "active": { "type": "boolean" },
                "score": { "type": "number" },
                "nickname": { "type": ["string", "null"] },
                "tier": { "enum": ["free", "pro", "enterprise"] },
                "roles": { "type": "array", "items": { "type": "string" } },
                "address": { "$ref": "#/$defs/Address" }
              }
            },
            "items": {
              "type": "array",
              "items": { "$ref": "#/$defs/LineItem" }
            },
            "labels": {
              "type": "object",
              "additionalProperties": { "type": "string" }
            }
          }
        }
        """;

    private const string ValidOrderJson = """
        {
          "user": {
            "id": 42,
            "name": "Alice",
            "active": true,
            "score": 98.5,
            "nickname": null,
            "tier": "pro",
            "roles": ["admin", "editor"],
            "address": { "city": "Madison", "zip": "53703" }
          },
          "items": [
            { "sku": "A1", "price": 25, "qty": 2 },
            { "sku": "B2", "price": 60, "qty": 1 }
          ],
          "labels": {
            "env": "prod",
            "region": "us-central"
          }
        }
        """;

    [Theory]
    [InlineData("user.id == 42 && user.active && user.score > 90.0")]
    [InlineData("user.tier == 'pro' && 'admin' in user.roles")]
    [InlineData("user.address.city == 'Madison' && has(user.address.zip)")]
    [InlineData("items.exists(i, i.sku == 'B2' && i.price * i.qty >= 60)")]
    [InlineData("labels['env'] == 'prod'")]
    public void ValidExpressions_PassStaticCheckAndEvaluate(string expression)
    {
        CelEnv env = JsonSchemaEnv.Create(OrderSchema);
        ParseResult parsed = env.Parse(expression);
        Assert.False(parsed.HasErrors);

        CheckResult checkedAst = env.Check(parsed.Ast!);
        Assert.False(checkedAst.HasErrors, string.Join("; ", checkedAst.Issues));

        CelProgram program = env.Program(parsed.Ast!);
        using JsonDocument doc = JsonDocument.Parse(ValidOrderJson);
        Assert.Equal(BoolValue.True, program.EvalJson(doc));
    }

    [Theory]
    [InlineData("unknownRoot == 1")]
    [InlineData("user.nonExistentField == 1")]
    [InlineData("user.address.country == 'US'")]
    [InlineData("user.id == 'not-an-int'")]
    [InlineData("user.active + 1 == 2")]
    [InlineData("items.exists(i, i.typo == 'A1')")]
    [InlineData("items.exists(i, i.price == '60')")]
    [InlineData("labels['env'] == 123")]
    public void InvalidExpressions_FailStaticTypeCheck(string expression)
    {
        CelEnv env = JsonSchemaEnv.Create(OrderSchema);
        ParseResult parsed = env.Parse(expression);
        Assert.False(parsed.HasErrors);

        CheckResult checkedAst = env.Check(parsed.Ast!);
        Assert.True(checkedAst.HasErrors, $"Expected static type error for: {expression}");
    }

    [Fact]
    public void CreateForVariable_ChecksAndEvaluatesWithJsonVariableActivation()
    {
        CelEnv env = JsonSchemaEnv.CreateForVariable("order", OrderSchema);
        ParseResult parsed = env.Parse("order.user.address.city == 'Madison'");
        CheckResult check = env.Check(parsed.Ast!);
        Assert.False(check.HasErrors, string.Join("; ", check.Issues));

        CheckResult badCheck = env.Check(env.Parse("order.user.address.missing == 'x'").Ast!);
        Assert.True(badCheck.HasErrors);

        CelProgram program = env.Program(parsed.Ast!);
        using JsonDocument doc = JsonDocument.Parse(ValidOrderJson);
        var activation = new JsonVariableActivation("order", doc.RootElement);
        Assert.Equal(BoolValue.True, program.Eval(activation));
    }

    [Fact]
    public void AllOfAndRecursiveRefs_AreSupported()
    {
        const string schema = """
            {
              "$defs": {
                "Base": {
                  "type": "object",
                  "properties": { "id": { "type": "integer" } }
                },
                "TreeNode": {
                  "allOf": [
                    { "$ref": "#/$defs/Base" },
                    {
                      "type": "object",
                      "properties": {
                        "label": { "type": "string" },
                        "children": {
                          "type": "array",
                          "items": { "$ref": "#/$defs/TreeNode" }
                        }
                      }
                    }
                  ]
                }
              },
              "type": "object",
              "properties": {
                "root": { "$ref": "#/$defs/TreeNode" }
              }
            }
            """;

        CelEnv env = JsonSchemaEnv.Create(schema);

        ParseResult okParsed = env.Parse("root.id == 1 && root.children.exists(c, c.label == 'leaf')");
        CheckResult ok = env.Check(okParsed.Ast!);
        Assert.False(ok.HasErrors, string.Join("; ", ok.Issues));

        CheckResult bad = env.Check(env.Parse("root.children.exists(c, c.label == 999)").Ast!);
        Assert.True(bad.HasErrors);

        CelProgram program = env.Program(okParsed.Ast!);
        CelValue result = program.EvalJson("""{"root": {"id": 1, "label": "top", "children": [{"id": 2, "label": "leaf", "children": []}]}}""");
        Assert.Equal(BoolValue.True, result);
    }

    [Fact]
    public void StrictObjectProperties_False_AllowsDynamicExtraFields()
    {
        const string schema = """
            {
              "type": "object",
              "properties": {
                "user": {
                  "type": "object",
                  "properties": { "name": { "type": "string" } }
                }
              }
            }
            """;

        CelEnv strictEnv = JsonSchemaEnv.Create(schema, schemaOptions: new JsonSchemaOptions { StrictObjectProperties = true });
        CelEnv looseEnv = JsonSchemaEnv.Create(schema, schemaOptions: new JsonSchemaOptions { StrictObjectProperties = false });

        Assert.True(strictEnv.Check(strictEnv.Parse("user.extra == 'ok'").Ast!).HasErrors);
        Assert.False(looseEnv.Check(looseEnv.Parse("user.extra == 'ok'").Ast!).HasErrors);
    }

    [Fact]
    public void CreateFromDotNetType_ChecksAndEvaluates()
    {
        CelEnv env = JsonSchemaEnv.Create<InvoiceDto>();

        ParseResult valid = env.Parse("customer.active && customer.id == 7 && total >= 100.0 && 'vip' in customer.roles");
        CheckResult validCheck = env.Check(valid.Ast!);
        Assert.False(validCheck.HasErrors, string.Join("; ", validCheck.Issues));

        Assert.True(env.Check(env.Parse("customer.nonExistent == 1").Ast!).HasErrors);
        Assert.True(env.Check(env.Parse("customer.id == 'seven'").Ast!).HasErrors);

        string json = JsonSerializer.Serialize(
            new InvoiceDto(new CustomerDto(7, "Ada", true, ["vip", "beta"]), 149.99),
            SchemaTestJsonContext.Default.InvoiceDto);

        Assert.True(env.Program(valid.Ast!).EvalJsonBool(json));
    }

    [Fact]
    public void CreateForVariableFromDotNetType_Works()
    {
        CelEnv env = JsonSchemaEnv.CreateForVariable<InvoiceDto>("inv");

        ParseResult valid = env.Parse("inv.customer.name == 'Ada' && inv.total > 50.0");
        CheckResult check = env.Check(valid.Ast!);
        Assert.False(check.HasErrors, string.Join("; ", check.Issues));

        Assert.True(env.Check(env.Parse("inv.customer.badField == 1").Ast!).HasErrors);

        string json = JsonSerializer.Serialize(
            new InvoiceDto(new CustomerDto(1, "Ada", true, []), 99.5),
            SchemaTestJsonContext.Default.InvoiceDto);
        using JsonDocument doc = JsonDocument.Parse(json);

        var activation = new JsonVariableActivation("inv", doc.RootElement);
        Assert.True(env.Program(valid.Ast!).Eval(activation).AsBool());
    }

    [Fact]
    public void MapFormats_MapsDateTimeDurationAndByteToNativeCelTypes()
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
    public void AnyOfOneOfConstEnumAdditionalPropertiesAndUntypedArrays_ResolveProperly()
    {
        const string schema = """
            {
              "type": "object",
              "maxProperties": 20,
              "properties": {
                "optStr": { "anyOf": [{ "type": "string" }, { "type": "null" }] },
                "oneOfInt": { "oneOf": [{ "type": "integer" }, { "type": "null" }] },
                "mixedUnion": { "anyOf": [{ "type": "string" }, { "type": "integer" }] },
                "constStr": { "const": "fixed" },
                "constInt": { "const": 42 },
                "constBool": { "const": true },
                "intEnum": { "enum": [1, 2, 3, null] },
                "mixedEnum": { "enum": ["a", 1] },
                "untypedArr": { "type": "array" },
                "openObj": { "type": "object", "properties": { "a": { "type": "integer" } }, "additionalProperties": true },
                "closedObj": { "type": "object", "properties": { "a": { "type": "integer" } }, "additionalProperties": false },
                "typedAddObj": { "type": "object", "properties": { "a": { "type": "integer" } }, "additionalProperties": { "type": "string" } },
                "freeMap": { "type": "object" },
                "onlyNull": { "type": ["null"] }
              }
            }
            """;

        CelEnv env = JsonSchemaEnv.Create(schema);

        Assert.False(env.Check(env.Parse(
            "optStr == 'x' && oneOfInt == 1 && constStr == 'fixed' && constInt == 42 && constBool " +
            "&& intEnum == 2 && size(untypedArr) >= 0 && openObj.anything == 'ok' && typedAddObj.extra == 'str' && freeMap['k'] == 1").Ast!).HasErrors);

        Assert.True(env.Check(env.Parse("closedObj.extra == 1").Ast!).HasErrors);
        Assert.True(env.Check(env.Parse("typedAddObj.extra == 123").Ast!).HasErrors);
        Assert.True(env.Check(env.Parse("optStr == 123").Ast!).HasErrors);
    }

    [Fact]
    public void CreateWithJsonTypeInfo_SupportsAotSafeSchemaExport()
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        };
#if NET11_0_OR_GREATER
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<InvoiceDto> typeInfo = opts.GetTypeInfo<InvoiceDto>();
#else
        var typeInfo = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<InvoiceDto>)opts.GetTypeInfo(typeof(InvoiceDto));
#endif

        CelEnv rootEnv = JsonSchemaEnv.Create(typeInfo);
        Assert.False(rootEnv.Check(rootEnv.Parse("customer.id == 1 && total > 0.0").Ast!).HasErrors);
        Assert.True(rootEnv.Check(rootEnv.Parse("customer.missing == 1").Ast!).HasErrors);

        CelEnv varEnv = JsonSchemaEnv.CreateForVariable("inv", typeInfo);
        Assert.False(varEnv.Check(varEnv.Parse("inv.customer.name == 'Ada'").Ast!).HasErrors);
        Assert.True(varEnv.Check(varEnv.Parse("inv.customer.id == 'bad'").Ast!).HasErrors);
    }

    [Fact]
    public void SourceGeneratedJsonTypeInfo_SupportsEnvAndTypeProviderWithoutReflection()
    {
        CelEnv rootEnv = JsonSchemaEnv.Create(SchemaTestJsonContext.Default.AotInvoiceDto);
        ParseResult parsed = rootEnv.Parse("customer.active && customer.id == 7 && total >= 100.0 && 'vip' in customer.roles");
        Assert.False(rootEnv.Check(parsed.Ast!).HasErrors);
        Assert.True(rootEnv.Check(rootEnv.Parse("customer.nonExistent == 1").Ast!).HasErrors);

        string json = JsonSerializer.Serialize(
            new AotInvoiceDto(new AotCustomerDto(7, "Ada", true, ["vip"]), 149.99),
            SchemaTestJsonContext.Default.AotInvoiceDto);
        Assert.True(rootEnv.Program(parsed.Ast!).EvalJsonBool(json));

        CelEnv varEnv = JsonSchemaEnv.CreateForVariable("inv", SchemaTestJsonContext.Default.AotInvoiceDto);
        Assert.False(varEnv.Check(varEnv.Parse("inv.customer.name == 'Ada'").Ast!).HasErrors);
        Assert.True(varEnv.Check(varEnv.Parse("inv.customer.id == 'bad'").Ast!).HasErrors);

        JsonSchemaTypeProvider provider = JsonSchemaTypeProvider.FromTypeInfo(
            SchemaTestJsonContext.Default.AotInvoiceDto,
            exporterOptions: new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
        Assert.Equal(2, provider.RootDeclarations.Count);
        Assert.NotNull(provider.CostEstimator);
        Assert.NotNull(provider.CreateJsonOptions());
    }

    [Fact]
    public void OpenApi30NullablePatternPropertiesAndDependentRequired_AreSupported()
    {
        const string openApiSchema = """
            {
              "components": {
                "schemas": {
                  "TagInfo": {
                    "type": "object",
                    "properties": {
                      "label": { "type": "string", "nullable": true }
                    }
                  }
                }
              },
              "type": "object",
              "dependentRequired": {
                "creditCard": ["billingZip"]
              },
              "properties": {
                "nickname": { "type": "string", "nullable": true },
                "creditCard": { "type": "string", "nullable": true },
                "billingZip": { "type": "string" },
                "tag": {
                  "allOf": [{ "$ref": "#/components/schemas/TagInfo" }],
                  "nullable": true
                },
                "headers": {
                  "patternProperties": {
                    "^x_": { "type": "string" }
                  }
                },
                "ext": {
                  "type": "object",
                  "properties": {
                    "id": { "type": "integer" }
                  },
                  "patternProperties": {
                    "^meta_": { "type": "string" }
                  },
                  "additionalProperties": false
                }
              }
            }
            """;

        CelEnv env = JsonSchemaEnv.Create(openApiSchema);

        Assert.False(env.Check(env.Parse(
            "nickname == 'ada' && tag.label == 'vip' && headers['x_tenant'] == 'acme' && ext.id == 1 && ext.meta_env == 'prod'").Ast!).HasErrors);

        // Pattern property type is enforced (meta_env is string, not int)
        Assert.True(env.Check(env.Parse("ext.meta_env == 123").Ast!).HasErrors);

        // Non-matching field on ext with additionalProperties: false is rejected
        Assert.True(env.Check(env.Parse("ext.otherField == 'nope'").Ast!).HasErrors);
    }
}
