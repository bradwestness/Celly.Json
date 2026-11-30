using Celly.Ast;

namespace Celly.Json.Query;

/// <summary>
/// Declarative safety guardrails enforced against a parsed CEL AST before query translation.
/// Protects APIs accepting untrusted <c>?filter=</c> or <c>?orderBy=</c> expressions from
/// overly deep ASTs, oversized <c>in [...]</c> lists, nested comprehension DoS, or queries
/// targeting sensitive/unindexed fields.
/// </summary>
public sealed class CelQueryPolicy
{
    /// <summary>
    /// Shared permissive default policy (no limits or field restrictions).
    /// </summary>
    public static CelQueryPolicy Default { get; } = new();

    /// <summary>
    /// Gets the maximum permitted AST depth, or <see langword="null"/> for unlimited.
    /// </summary>
    public int? MaxAstDepth { get; init; }

    /// <summary>
    /// Gets the maximum number of elements permitted in a CEL list literal (such as <c>in [...]</c>),
    /// or <see langword="null"/> for unlimited.
    /// </summary>
    public int? MaxInListSize { get; init; }

    /// <summary>
    /// Gets the maximum nesting depth of <c>exists()</c> / <c>all()</c> comprehensions
    /// (<c>0</c> disables comprehensions), or <see langword="null"/> for unlimited.
    /// </summary>
    public int? MaxComprehensionDepth { get; init; }

    /// <summary>
    /// Gets an optional allowlist of dotted CEL field paths (e.g., <c>"tier"</c>, <c>"user.age"</c>, <c>"items.price"</c>).
    /// When set, referencing any field path not in this set fails validation.
    /// </summary>
    public IReadOnlySet<string>? AllowedFields { get; init; }

    /// <summary>
    /// Gets an optional denylist of dotted CEL field paths or prefixes (e.g., <c>"passwordHash"</c>, <c>"internal"</c>).
    /// When set, referencing a matching field or any descendant under a denied prefix fails validation.
    /// </summary>
    public IReadOnlySet<string>? DeniedFields { get; init; }

    /// <summary>
    /// Validates <paramref name="ast"/> against this policy, throwing <see cref="CelQueryTranslationException"/>
    /// on the first violation.
    /// </summary>
    public void Validate(CelAbstractSyntax ast, string? stripRootVariable = null)
    {
        ArgumentNullException.ThrowIfNull(ast);

        if (MaxAstDepth is null &&
            MaxInListSize is null &&
            MaxComprehensionDepth is null &&
            AllowedFields is null &&
            DeniedFields is null)
        {
            return;
        }

        var iterScopes = new Dictionary<string, string?>(StringComparer.Ordinal);
        Walk(ast.Expr, depth: 1, comprehensionDepth: 0, stripRootVariable, iterScopes, isComprehensionRange: false);
    }

    private void Walk(
        Expr expr,
        int depth,
        int comprehensionDepth,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes,
        bool isComprehensionRange)
    {
        if (MaxAstDepth is int maxDepth && depth > maxDepth)
        {
            throw new CelQueryTranslationException($"CEL expression exceeds maximum AST depth of {maxDepth}.");
        }

        switch (expr)
        {
            case ConstExpr:
                return;

            case IdentExpr id:
                if (iterScopes.ContainsKey(id.Name))
                {
                    return;
                }

                if (stripRootVariable is not null && string.Equals(id.Name, stripRootVariable, StringComparison.Ordinal))
                {
                    return;
                }

                ValidateFieldPath(id.Name, isComprehensionRange);
                return;

            case SelectExpr sel:
                if (TryExtractPath(sel, stripRootVariable, iterScopes, out string? selectPath))
                {
                    if (selectPath is not null)
                    {
                        ValidateFieldPath(selectPath, isComprehensionRange);
                    }

                    return;
                }

                Walk(sel.Operand, depth + 1, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
                return;

            case CallExpr call:
                WalkCall(call, depth, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange);
                return;

            case ListExpr list:
                WalkList(list, depth, comprehensionDepth, stripRootVariable, iterScopes);
                return;

            case ComprehensionExpr comp:
                WalkComprehension(comp, depth, comprehensionDepth, stripRootVariable, iterScopes);
                return;
        }
    }

    private void WalkCall(
        CallExpr call,
        int depth,
        int comprehensionDepth,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes,
        bool isComprehensionRange)
    {
        if (call.Function == "_[_]" &&
            call.Args.Count == 2 &&
            call.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } &&
            TryExtractPath(call, stripRootVariable, iterScopes, out string? indexPath))
        {
            if (indexPath is not null)
            {
                ValidateFieldPath(indexPath, isComprehensionRange);
            }

            return;
        }

        if (call.Target is not null)
        {
            Walk(call.Target, depth + 1, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
        }

        foreach (Expr arg in call.Args)
        {
            Walk(arg, depth + 1, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
        }
    }

    private void WalkList(
        ListExpr list,
        int depth,
        int comprehensionDepth,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes)
    {
        if (MaxInListSize is int maxList && list.Elements.Count > maxList)
        {
            throw new CelQueryTranslationException(
                $"CEL list literal contains {list.Elements.Count} elements, exceeding maximum allowed size of {maxList}.");
        }

        foreach (Expr element in list.Elements)
        {
            Walk(element, depth + 1, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
        }
    }

    private void WalkComprehension(
        ComprehensionExpr comp,
        int depth,
        int comprehensionDepth,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes)
    {
        int nextCompDepth = comprehensionDepth + 1;
        if (MaxComprehensionDepth is int maxComp && nextCompDepth > maxComp)
        {
            throw new CelQueryTranslationException(
                $"CEL comprehension nesting depth {nextCompDepth} exceeds maximum allowed depth of {maxComp}.");
        }

        Walk(comp.IterRange, depth + 1, comprehensionDepth, stripRootVariable, iterScopes, isComprehensionRange: true);

        TryExtractPath(comp.IterRange, stripRootVariable, iterScopes, out string? rangePath);

        bool hadIter = iterScopes.TryGetValue(comp.IterVar, out string? prevIter);
        bool hadAccu = iterScopes.TryGetValue(comp.AccuVar, out string? prevAccu);
        iterScopes[comp.IterVar] = rangePath;
        iterScopes[comp.AccuVar] = null;

        try
        {
            Walk(comp.AccuInit, depth + 1, nextCompDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
            Walk(comp.LoopCondition, depth + 1, nextCompDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
            Walk(comp.LoopStep, depth + 1, nextCompDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
            Walk(comp.Result, depth + 1, nextCompDepth, stripRootVariable, iterScopes, isComprehensionRange: false);
        }
        finally
        {
            if (hadIter)
            {
                iterScopes[comp.IterVar] = prevIter;
            }
            else
            {
                iterScopes.Remove(comp.IterVar);
            }

            if (hadAccu)
            {
                iterScopes[comp.AccuVar] = prevAccu;
            }
            else
            {
                iterScopes.Remove(comp.AccuVar);
            }
        }
    }

    private void ValidateFieldPath(string fieldPath, bool isComprehensionRange)
    {
        if (DeniedFields is not null)
        {
            if (DeniedFields.Contains(fieldPath) || HasDeniedPrefix(fieldPath, DeniedFields))
            {
                throw new CelQueryTranslationException($"Field '{fieldPath}' is denied by query policy.");
            }
        }

        if (AllowedFields is not null && !AllowedFields.Contains(fieldPath))
        {
            if (isComprehensionRange && HasAllowedDescendant(fieldPath, AllowedFields))
            {
                return;
            }

            throw new CelQueryTranslationException($"Field '{fieldPath}' is not allowed by query policy.");
        }
    }

    private static bool HasDeniedPrefix(string fieldPath, IReadOnlySet<string> denied)
    {
        int dot = fieldPath.IndexOf('.');
        while (dot > 0)
        {
            if (denied.Contains(fieldPath[..dot]))
            {
                return true;
            }

            dot = fieldPath.IndexOf('.', dot + 1);
        }

        return false;
    }

    private static bool HasAllowedDescendant(string rangePath, IReadOnlySet<string> allowed)
    {
        string prefix = rangePath + ".";
        foreach (string candidate in allowed)
        {
            if (candidate.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractPath(
        Expr expr,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes,
        out string? path)
    {
        var segments = new List<string>();
        if (!CollectSegments(expr, stripRootVariable, iterScopes, segments))
        {
            path = null;
            return false;
        }

        path = segments.Count == 0 ? null : string.Join('.', segments);
        return true;
    }

    private static bool CollectSegments(
        Expr expr,
        string? stripRootVariable,
        Dictionary<string, string?> iterScopes,
        List<string> segments)
    {
        switch (expr)
        {
            case IdentExpr id:
                if (iterScopes.TryGetValue(id.Name, out string? rangePrefix))
                {
                    if (!string.IsNullOrEmpty(rangePrefix))
                    {
                        segments.Add(rangePrefix);
                    }

                    return true;
                }

                if (stripRootVariable is not null && string.Equals(id.Name, stripRootVariable, StringComparison.Ordinal))
                {
                    return true;
                }

                segments.Add(id.Name);
                return true;

            case SelectExpr sel:
                if (!CollectSegments(sel.Operand, stripRootVariable, iterScopes, segments))
                {
                    return false;
                }

                segments.Add(sel.Field);
                return true;

            case CallExpr { Function: "_[_]", Args.Count: 2 } idx when idx.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } key:
                if (!CollectSegments(idx.Args[0], stripRootVariable, iterScopes, segments))
                {
                    return false;
                }

                segments.Add(key.Value.StringValue);
                return true;

            default:
                return false;
        }
    }
}
