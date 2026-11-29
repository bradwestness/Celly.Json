using System.Text.Json;
using Celly.Checking;
using Celly.Parsing;
using Celly.Values;

namespace Celly.Json.Tests;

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
}
