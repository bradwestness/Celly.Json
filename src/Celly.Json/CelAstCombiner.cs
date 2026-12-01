using Celly.Ast;
using Celly.Checking;
using Celly.Types;

namespace Celly.Json;

/// <summary>
/// Internal helper that composes two <see cref="CelAbstractSyntax"/> trees with logical AND/OR,
/// renumbering node IDs on the right-hand tree so checked type and reference annotations never collide.
/// </summary>
internal static class CelAstCombiner
{
    internal static CelAbstractSyntax CombineLogical(CelAbstractSyntax left, CelAbstractSyntax right, bool isAnd)
    {
        if (TryGetBoolConst(left.Expr, out bool leftBool))
        {
            return isAnd
                ? (leftBool ? right : left)
                : (leftBool ? left : right);
        }

        if (TryGetBoolConst(right.Expr, out bool rightBool))
        {
            return isAnd
                ? (rightBool ? left : right)
                : (rightBool ? right : left);
        }

        long offset = GetMaxId(left.Expr);
        Expr shiftedRight = ShiftIds(right.Expr, offset);
        long rootId = Math.Max(offset, GetMaxId(shiftedRight)) + 1;
        string fn = isAnd ? "_&&_" : "_||_";
        var combinedExpr = new CallExpr(rootId, null, fn, [left.Expr, shiftedRight]);

        var ast = new CelAbstractSyntax(combinedExpr, left.SourceInfo);
        Dictionary<long, CelType>? typeMap = MergeTypeMaps(left.TypeMap, right.TypeMap, offset, rootId);
        if (typeMap is not null)
        {
            Dictionary<long, ReferenceInfo> refMap = MergeRefMaps(left.ReferenceMap, right.ReferenceMap, offset);
            ast.AnnotateChecked(typeMap, refMap);
        }

        return ast;
    }

    internal static long GetMaxId(Expr root)
    {
        long max = 0;
        foreach (Expr node in AstTools.DescendantsAndSelf(root))
        {
            if (node.Id > max)
            {
                max = node.Id;
            }
        }

        return max;
    }

    private static bool TryGetBoolConst(Expr expr, out bool value)
    {
        if (expr is ConstExpr { Value.Kind: ConstantKind.Bool } c)
        {
            value = c.Value.BoolValue;
            return true;
        }

        value = false;
        return false;
    }

    private static Expr ShiftIds(Expr expr, long offset) => expr switch
    {
        ConstExpr c => new ConstExpr(c.Id + offset, c.Value),
        IdentExpr id => new IdentExpr(id.Id + offset, id.Name),
        SelectExpr sel => new SelectExpr(sel.Id + offset, ShiftIds(sel.Operand, offset), sel.Field, sel.TestOnly),
        CallExpr call => new CallExpr(
            call.Id + offset,
            call.Target is not null ? ShiftIds(call.Target, offset) : null,
            call.Function,
            [.. call.Args.Select(a => ShiftIds(a, offset))]),
        ListExpr list => new ListExpr(
            list.Id + offset,
            [.. list.Elements.Select(e => ShiftIds(e, offset))],
            list.OptionalIndices),
        MapExpr map => new MapExpr(
            map.Id + offset,
            [.. map.Entries.Select(e => new MapEntry(e.Id + offset, ShiftIds(e.Key, offset), ShiftIds(e.Value, offset), e.Optional))]),
        StructExpr st => new StructExpr(
            st.Id + offset,
            st.MessageName,
            [.. st.Fields.Select(f => new StructField(f.Id + offset, f.Name, ShiftIds(f.Value, offset), f.Optional))]),
        ComprehensionExpr comp => new ComprehensionExpr(
            comp.Id + offset,
            comp.IterVar,
            comp.IterVar2,
            ShiftIds(comp.IterRange, offset),
            comp.AccuVar,
            ShiftIds(comp.AccuInit, offset),
            ShiftIds(comp.LoopCondition, offset),
            ShiftIds(comp.LoopStep, offset),
            ShiftIds(comp.Result, offset)),
        _ => expr,
    };

    private static Dictionary<long, CelType>? MergeTypeMaps(
        IReadOnlyDictionary<long, CelType>? left,
        IReadOnlyDictionary<long, CelType>? right,
        long rightOffset,
        long rootId)
    {
        if (left is null && right is null)
        {
            return null;
        }

        var merged = new Dictionary<long, CelType>();
        if (left is not null)
        {
            foreach (KeyValuePair<long, CelType> kvp in left)
            {
                merged[kvp.Key] = kvp.Value;
            }
        }

        if (right is not null)
        {
            foreach (KeyValuePair<long, CelType> kvp in right)
            {
                merged[kvp.Key + rightOffset] = kvp.Value;
            }
        }

        merged[rootId] = CelType.Bool;
        return merged;
    }

    private static Dictionary<long, ReferenceInfo> MergeRefMaps(
        IReadOnlyDictionary<long, ReferenceInfo>? left,
        IReadOnlyDictionary<long, ReferenceInfo>? right,
        long rightOffset)
    {
        var merged = new Dictionary<long, ReferenceInfo>();
        if (left is not null)
        {
            foreach (KeyValuePair<long, ReferenceInfo> kvp in left)
            {
                merged[kvp.Key] = kvp.Value;
            }
        }

        if (right is not null)
        {
            foreach (KeyValuePair<long, ReferenceInfo> kvp in right)
            {
                merged[kvp.Key + rightOffset] = kvp.Value;
            }
        }

        return merged;
    }
}
