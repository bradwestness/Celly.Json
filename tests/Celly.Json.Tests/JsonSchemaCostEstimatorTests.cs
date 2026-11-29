using Celly.Checking;
using Celly.Parsing;

namespace Celly.Json.Tests;

public sealed class JsonSchemaCostEstimatorTests
{
    private const string BoundedSchema = """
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

    [Fact]
    public void EstimateCost_BoundsExpressionCostFromSchemaLimits()
    {
        var provider = JsonSchemaTypeProvider.FromJson(BoundedSchema);
        CelEnv env = JsonSchemaEnv.Create(BoundedSchema);

        ParseResult parsed = env.Parse("roles.exists(r, r == 'admin') && name.startsWith('A')");
        Assert.False(env.Check(parsed.Ast!).HasErrors);

        CostEstimate boundedCost = env.EstimateCost(parsed.Ast!, provider.CostEstimator);
        Assert.False(boundedCost.IsUnbounded);
        Assert.True(boundedCost.Max is > 0 and < 1_000);
    }

    [Fact]
    public void ForVariable_BoundsVariablePrefixedExpressions()
    {
        var provider = JsonSchemaTypeProvider.FromJson(BoundedSchema);
        JsonSchemaCostEstimator prefixed = provider.CostEstimator.ForVariable("req");
        CelEnv varEnv = JsonSchemaEnv.CreateForVariable("req", BoundedSchema);

        ParseResult varParsed = varEnv.Parse("req.roles.exists(r, r == 'admin')");
        Assert.False(varEnv.Check(varParsed.Ast!).HasErrors);

        CostEstimate varCost = varEnv.EstimateCost(varParsed.Ast!, prefixed);
        Assert.False(varCost.IsUnbounded);
    }
}
