using System.Text.Json;
using Celly.Ast;
using Celly.Values;
using Xunit;

namespace Celly.Json.Tests;

public sealed class CelPartialEvaluatorTests
{
    [Fact]
    public void Fold_SubstitutesKnownUserFieldsAndSimplifiesPolicy()
    {
        using JsonDocument ctxDoc = JsonDocument.Parse("""
            {
              "user": {
                "tenantId": "acme",
                "roles": ["viewer", "analyst"],
                "minLevel": 3
              }
            }
            """);

        CelAbstractSyntax residual = CelPartialEvaluator.Fold(
            "('admin' in user.roles || doc.tenantId == user.tenantId) && doc.level >= user.minLevel",
            ctxDoc.RootElement);

        string unparsed = Unparser.Unparse(residual.Expr);
        Assert.Contains("doc.tenantId == \"acme\"", unparsed, StringComparison.Ordinal);
        Assert.Contains("doc.level >= 3", unparsed, StringComparison.Ordinal);
        Assert.DoesNotContain("user", unparsed, StringComparison.Ordinal);
    }

    [Fact]
    public void Fold_AdminBypassShortCircuitsEntirePolicyToTrue()
    {
        using JsonDocument ctxDoc = JsonDocument.Parse("""
            {
              "user": {
                "tenantId": "acme",
                "roles": ["admin"]
              }
            }
            """);

        CelAbstractSyntax residual = CelPartialEvaluator.Fold(
            "'admin' in user.roles || doc.tenantId == user.tenantId",
            ctxDoc.RootElement);

        var constant = Assert.IsType<ConstExpr>(residual.Expr);
        Assert.Equal(ConstantKind.Bool, constant.Value.Kind);
        Assert.True(constant.Value.BoolValue);
    }

    [Fact]
    public void Fold_UnauthorizedUserShortCircuitsAndToFalse()
    {
        var known = new Dictionary<string, CelValue>
        {
            ["isActive"] = BoolValue.False,
        };

        CelAbstractSyntax residual = CelPartialEvaluator.Fold(
            "isActive && doc.status == 'open'",
            known);

        var constant = Assert.IsType<ConstExpr>(residual.Expr);
        Assert.Equal(ConstantKind.Bool, constant.Value.Kind);
        Assert.False(constant.Value.BoolValue);
    }

    [Fact]
    public void Fold_HandlesLogicalNotDoubleNegationAndTernary()
    {
        var known = new Dictionary<string, CelValue>
        {
            ["flag"] = BoolValue.True,
            ["tier"] = StringValue.Of("pro"),
        };

        CelAbstractSyntax notFolded = CelPartialEvaluator.Fold("!flag", known);
        Assert.False(Assert.IsType<ConstExpr>(notFolded.Expr).Value.BoolValue);

        CelAbstractSyntax doubleNeg = CelPartialEvaluator.Fold("!!(doc.active)", known);
        Assert.IsType<SelectExpr>(doubleNeg.Expr);

        CelAbstractSyntax ternaryTrue = CelPartialEvaluator.Fold("flag ? doc.price > 10 : doc.price > 100", known);
        Assert.Equal("doc.price > 10", Unparser.Unparse(ternaryTrue.Expr));

        CelAbstractSyntax ternaryFalse = CelPartialEvaluator.Fold("tier == 'free' ? doc.price > 10 : doc.price > 100", known);
        Assert.Equal("doc.price > 100", Unparser.Unparse(ternaryFalse.Expr));

        CelAbstractSyntax ternaryResidual = CelPartialEvaluator.Fold("doc.vip ? tier : 'basic'", known);
        Assert.Contains("\"pro\"", Unparser.Unparse(ternaryResidual.Expr), StringComparison.Ordinal);
    }

    [Fact]
    public void Fold_HandlesHasOnKnownAndUnknownObjects()
    {
        using JsonDocument ctxDoc = JsonDocument.Parse("""{"user":{"tenantId":"acme"}}""");

        CelAbstractSyntax hasPresent = CelPartialEvaluator.Fold("has(user.tenantId) && doc.active", ctxDoc.RootElement);
        Assert.Equal("doc.active", Unparser.Unparse(hasPresent.Expr));

        CelAbstractSyntax hasMissing = CelPartialEvaluator.Fold("has(user.department) && doc.active", ctxDoc.RootElement);
        Assert.False(Assert.IsType<ConstExpr>(hasMissing.Expr).Value.BoolValue);

        CelAbstractSyntax hasUnknown = CelPartialEvaluator.Fold("has(doc.email)", ctxDoc.RootElement);
        var sel = Assert.IsType<SelectExpr>(hasUnknown.Expr);
        Assert.True(sel.TestOnly);
    }

    [Fact]
    public void Fold_HandlesComprehensionsKnownAndPartial()
    {
        using JsonDocument ctxDoc = JsonDocument.Parse("""
            {
              "user": {
                "roles": ["editor", "admin"],
                "dept": "engineering"
              }
            }
            """);

        CelAbstractSyntax fullyKnown = CelPartialEvaluator.Fold(
            "user.roles.exists(r, r == 'admin')",
            ctxDoc.RootElement);
        Assert.True(Assert.IsType<ConstExpr>(fullyKnown.Expr).Value.BoolValue);

        CelAbstractSyntax partiallyKnown = CelPartialEvaluator.Fold(
            "doc.tags.exists(t, t == user.dept)",
            ctxDoc.RootElement);
        string unparsed = Unparser.Unparse(partiallyKnown.Expr);
        Assert.Contains("\"engineering\"", unparsed, StringComparison.Ordinal);
        Assert.DoesNotContain("user", unparsed, StringComparison.Ordinal);

        // Verify the folded residual AST evaluates accurately against a document
        using JsonDocument doc = JsonDocument.Parse("""{"doc":{"tags":["sales","engineering"]}}""");
        CelProgram prog = CelEnv.Default.Program(partiallyKnown);
        CelValue result = prog.Eval(new JsonElementActivation(doc.RootElement));
        Assert.Equal(BoolValue.True, result);
    }

    [Fact]
    public void Fold_HandlesScalarsListsMapsAndCheckedAst()
    {
        var env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "doc": {
                  "type": "object",
                  "properties": {
                    "count": { "type": "integer" },
                    "score": { "type": "number" },
                    "tag": { "type": "string" }
                  }
                },
                "limit": { "type": "integer" },
                "bonus": { "type": "number" },
                "allowed": { "type": "array", "items": { "type": "string" } }
              }
            }
            """);

        var known = new Dictionary<string, CelValue>
        {
            ["limit"] = IntValue.Of(10),
            ["bonus"] = DoubleValue.Of(2.5),
            ["allowed"] = ListValue.Of([StringValue.Of("a"), StringValue.Of("b")]),
        };

        CelAbstractSyntax residual = CelPartialEvaluator.Fold(
            "doc.count > limit + 5 && doc.score >= bonus && doc.tag in allowed",
            known,
            env);

        Assert.True(residual.IsChecked);
        string unparsed = Unparser.Unparse(residual.Expr);
        Assert.Contains("15", unparsed, StringComparison.Ordinal);
        Assert.Contains("2.5", unparsed, StringComparison.Ordinal);
        Assert.Contains("[\"a\", \"b\"]", unparsed, StringComparison.Ordinal);
    }

    [Fact]
    public void CombineAnd_And_CombineOr_ShortCircuitAndPreserveCheckedTypes()
    {
        var env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "tenantId": { "type": "string" },
                "age": { "type": "integer" }
              }
            }
            """);

        CelAbstractSyntax left = env.Parse("tenantId == 'acme'").Ast!;
        env.Check(left);
        CelAbstractSyntax right = env.Parse("age >= 21").Ast!;
        env.Check(right);

        CelAbstractSyntax combinedAnd = CelPartialEvaluator.CombineAnd(left, right);
        Assert.True(combinedAnd.IsChecked);
        Assert.Equal("tenantId == \"acme\" && age >= 21", Unparser.Unparse(combinedAnd.Expr));

        CelAbstractSyntax combinedOr = CelPartialEvaluator.CombineOr(left, right);
        Assert.True(combinedOr.IsChecked);
        Assert.Equal("tenantId == \"acme\" || age >= 21", Unparser.Unparse(combinedOr.Expr));

        CelAbstractSyntax trueAst = CelEnv.Default.Parse("true").Ast!;
        CelAbstractSyntax falseAst = CelEnv.Default.Parse("false").Ast!;

        Assert.Same(right, CelPartialEvaluator.CombineAnd(trueAst, right));
        Assert.Same(falseAst, CelPartialEvaluator.CombineAnd(falseAst, right));
        Assert.Same(left, CelPartialEvaluator.CombineAnd(left, trueAst));
        Assert.Same(falseAst, CelPartialEvaluator.CombineAnd(left, falseAst));

        Assert.Same(trueAst, CelPartialEvaluator.CombineOr(trueAst, right));
        Assert.Same(right, CelPartialEvaluator.CombineOr(falseAst, right));
        Assert.Same(trueAst, CelPartialEvaluator.CombineOr(left, trueAst));
        Assert.Same(left, CelPartialEvaluator.CombineOr(left, falseAst));
    }

    [Fact]
    public void Fold_ThrowsOnParseError()
    {
        var known = new Dictionary<string, CelValue>();
        Assert.Throws<InvalidOperationException>(() => CelPartialEvaluator.Fold("a ===", known));
    }

    [Fact]
    public void Fold_ThrowsOnTypeCheckError()
    {
        var env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "age": { "type": "integer" }
              }
            }
            """);
        Assert.Throws<InvalidOperationException>(() =>
            CelPartialEvaluator.Fold("age == 'not-an-int'", new Dictionary<string, CelValue>(), env));
    }

    [Fact]
    public void Fold_CoversRightHandBooleanShortCircuitMapListMethodCallsAndConstants()
    {
        var mapVal = MapValue.Build([new KeyValuePair<CelValue, CelValue>(StringValue.Of("k"), StringValue.Of("v"))]);
        var known = new Dictionary<string, CelValue>
        {
            ["t"] = BoolValue.True,
            ["f"] = BoolValue.False,
            ["n"] = NullValue.Instance,
            ["u"] = UintValue.Of(7u),
            ["b"] = BytesValue.Of("hi"u8.ToArray()),
            ["prefix"] = StringValue.Of("ab"),
            ["name"] = StringValue.Of("abcdef"),
            ["m"] = mapVal,
        };

        Assert.Equal("doc.active", Unparser.Unparse(CelPartialEvaluator.Fold("doc.active && t", known).Expr));
        Assert.False(Assert.IsType<ConstExpr>(CelPartialEvaluator.Fold("doc.active && f", known).Expr).Value.BoolValue);
        Assert.True(Assert.IsType<ConstExpr>(CelPartialEvaluator.Fold("doc.active || t", known).Expr).Value.BoolValue);
        Assert.Equal("doc.active", Unparser.Unparse(CelPartialEvaluator.Fold("doc.active || f", known).Expr));
        Assert.Equal("doc.active", Unparser.Unparse(CelPartialEvaluator.Fold("f || doc.active", known).Expr));
        Assert.Equal("!doc.active", Unparser.Unparse(CelPartialEvaluator.Fold("!doc.active", known).Expr));

        // Method call with known receiver & arg folds completely; with unknown receiver folds arg only
        Assert.True(Assert.IsType<ConstExpr>(CelPartialEvaluator.Fold("name.startsWith(prefix)", known).Expr).Value.BoolValue);
        Assert.Contains("\"ab\"", Unparser.Unparse(CelPartialEvaluator.Fold("doc.name.startsWith(prefix)", known).Expr), StringComparison.Ordinal);

        // MapValue select & has, null/uint/bytes constants, mixed list & map literal folding
        Assert.Equal("\"v\"", Unparser.Unparse(CelPartialEvaluator.Fold("m.k", known).Expr));
        Assert.True(Assert.IsType<ConstExpr>(CelPartialEvaluator.Fold("has(m.k)", known).Expr).Value.BoolValue);
        Assert.Contains("7u", Unparser.Unparse(CelPartialEvaluator.Fold("doc.u == u && doc.n == n && doc.b == b", known).Expr), StringComparison.Ordinal);
        Assert.Contains("7u", Unparser.Unparse(CelPartialEvaluator.Fold("[u, doc.id]", known).Expr), StringComparison.Ordinal);
        Assert.Contains("\"ab\"", Unparser.Unparse(CelPartialEvaluator.Fold("{'p': prefix, 'd': doc.id}", known).Expr), StringComparison.Ordinal);

        // Ast overloads
        CelAbstractSyntax ast = CelEnv.Default.Parse("doc.x == u").Ast!;
        Assert.Contains("7u", Unparser.Unparse(CelPartialEvaluator.Fold(ast, known).Expr), StringComparison.Ordinal);

        using JsonDocument ctxDoc = JsonDocument.Parse("""{"u": 9}""");
        Assert.Contains("9", Unparser.Unparse(CelPartialEvaluator.Fold(ast, ctxDoc.RootElement).Expr), StringComparison.Ordinal);
    }

    [Fact]
    public void CombineAnd_ShiftsComplexRightHandAstNodes()
    {
        CelAbstractSyntax left = CelEnv.Default.Parse("a == 1").Ast!;
        CelAbstractSyntax right = CelEnv.Default.Parse(
            "doc.tags.exists(t, t in ['x', 'y']) && {'k': doc.v}['k'] == 'ok'").Ast!;

        CelAbstractSyntax combined = CelPartialEvaluator.CombineAnd(left, right);
        string unparsed = Unparser.Unparse(combined.Expr);
        Assert.Contains("a == 1", unparsed, StringComparison.Ordinal);
        Assert.Contains("doc.tags", unparsed, StringComparison.Ordinal);
    }
}
