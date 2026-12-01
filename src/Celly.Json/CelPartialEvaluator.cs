using System.Text.Json;
using Celly.Ast;
using Celly.Interpreter;
using Celly.Parsing;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Partially evaluates a CEL <see cref="CelAbstractSyntax"/> against known runtime context
/// (such as <c>user.tenantId</c> or <c>user.roles</c>), folding known subexpressions, short-circuiting
/// boolean branches, and returning a simplified residual AST suitable for evaluation or SQL/database pushdown.
/// </summary>
public static class CelPartialEvaluator
{
    /// <summary>
    /// Folds known variables from <paramref name="knownContext"/> into <paramref name="ast"/>,
    /// returning a simplified residual <see cref="CelAbstractSyntax"/>.
    /// </summary>
    public static CelAbstractSyntax Fold(
        CelAbstractSyntax ast,
        IActivation knownContext,
        CelEnv? env = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(knownContext);

        var folder = new CelAstFolder(ast, knownContext, env ?? CelEnv.Default);
        return folder.Fold();
    }

    /// <summary>
    /// Parses (and optionally type-checks when <paramref name="env"/> has declarations) <paramref name="expression"/>
    /// and folds known variables from <paramref name="knownContext"/> into a simplified residual AST.
    /// </summary>
    public static CelAbstractSyntax Fold(
        string expression,
        IActivation knownContext,
        CelEnv? env = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(knownContext);

        CelAbstractSyntax ast = ParseAndCheck(expression, env);
        return Fold(ast, knownContext, env);
    }

    /// <summary>
    /// Folds known <see cref="CelValue"/> bindings from <paramref name="knownVariables"/> into <paramref name="ast"/>.
    /// </summary>
    public static CelAbstractSyntax Fold(
        CelAbstractSyntax ast,
        IReadOnlyDictionary<string, CelValue> knownVariables,
        CelEnv? env = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(knownVariables);

        return Fold(ast, new ValueActivation(knownVariables), env);
    }

    /// <summary>
    /// Parses <paramref name="expression"/> and folds known <see cref="CelValue"/> bindings from
    /// <paramref name="knownVariables"/> into a simplified residual AST.
    /// </summary>
    public static CelAbstractSyntax Fold(
        string expression,
        IReadOnlyDictionary<string, CelValue> knownVariables,
        CelEnv? env = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(knownVariables);

        return Fold(expression, new ValueActivation(knownVariables), env);
    }

    /// <summary>
    /// Folds top-level JSON properties from <paramref name="knownContext"/> (must be a JSON object)
    /// into <paramref name="ast"/>.
    /// </summary>
    public static CelAbstractSyntax Fold(
        CelAbstractSyntax ast,
        JsonElement knownContext,
        CelJsonOptions? jsonOptions = null,
        CelEnv? env = null)
    {
        ArgumentNullException.ThrowIfNull(ast);

        return Fold(ast, new JsonElementActivation(knownContext, jsonOptions), env);
    }

    /// <summary>
    /// Parses <paramref name="expression"/> and folds top-level JSON properties from
    /// <paramref name="knownContext"/> (must be a JSON object) into a simplified residual AST.
    /// </summary>
    public static CelAbstractSyntax Fold(
        string expression,
        JsonElement knownContext,
        CelJsonOptions? jsonOptions = null,
        CelEnv? env = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        return Fold(expression, new JsonElementActivation(knownContext, jsonOptions), env);
    }

    /// <summary>
    /// Combines two boolean CEL ASTs with logical AND (<c>&amp;&amp;</c>), short-circuiting
    /// constant boolean operands and preserving checked type annotations without node-ID collisions.
    /// Ideal for composing an ABAC policy AST with a user <c>?filter=</c> AST before SQL pushdown.
    /// </summary>
    public static CelAbstractSyntax CombineAnd(CelAbstractSyntax left, CelAbstractSyntax right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return CelAstCombiner.CombineLogical(left, right, isAnd: true);
    }

    /// <summary>
    /// Combines two boolean CEL ASTs with logical OR (<c>||</c>), short-circuiting
    /// constant boolean operands and preserving checked type annotations without node-ID collisions.
    /// </summary>
    public static CelAbstractSyntax CombineOr(CelAbstractSyntax left, CelAbstractSyntax right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return CelAstCombiner.CombineLogical(left, right, isAnd: false);
    }

    private static CelAbstractSyntax ParseAndCheck(string expression, CelEnv? env)
    {
        CelEnv effectiveEnv = env ?? CelEnv.Default;
        ParseResult parsed = effectiveEnv.Parse(expression);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new InvalidOperationException($"CEL parse error: {string.Join("; ", parsed.Issues)}");
        }

        if (env is not null && env.Settings.Declarations.Count > 0)
        {
            var check = env.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new InvalidOperationException($"CEL type check error: {string.Join("; ", check.Issues)}");
            }
        }

        return parsed.Ast;
    }
}
