using System.Diagnostics.CodeAnalysis;
using Celly.Ast;
using Celly.Checking;
using Celly.Interpreter;
using Celly.Providers;
using Celly.Types;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Internal recursive AST folder supporting <see cref="CelPartialEvaluator"/>.
/// </summary>
internal sealed class CelAstFolder
{
    private readonly CelAbstractSyntax _sourceAst;
    private readonly IActivation _knownContext;
    private readonly CelEnv _env;
    private readonly Dictionary<long, CelType>? _typeMap;
    private readonly Dictionary<long, ReferenceInfo>? _refMap;
    private readonly HashSet<string> _boundVars = new(StringComparer.Ordinal);
    private long _nextId;

    private readonly record struct FoldResult(Expr Expr, CelValue? KnownValue)
    {
        public bool IsKnown => KnownValue is not null;
    }

    public CelAstFolder(CelAbstractSyntax sourceAst, IActivation knownContext, CelEnv env)
    {
        _sourceAst = sourceAst;
        _knownContext = knownContext;
        _env = env;
        _nextId = CelAstCombiner.GetMaxId(sourceAst.Expr) + 1;

        if (sourceAst.TypeMap is not null)
        {
            _typeMap = new Dictionary<long, CelType>(sourceAst.TypeMap);
        }

        if (sourceAst.ReferenceMap is not null)
        {
            _refMap = new Dictionary<long, ReferenceInfo>(sourceAst.ReferenceMap);
        }
    }

    public CelAbstractSyntax Fold()
    {
        FoldResult root = FoldExpr(_sourceAst.Expr);
        var ast = new CelAbstractSyntax(root.Expr, _sourceAst.SourceInfo);
        if (_typeMap is not null)
        {
            ast.AnnotateChecked(_typeMap, _refMap ?? new Dictionary<long, ReferenceInfo>());
        }

        return ast;
    }

    private FoldResult FoldExpr(Expr expr) => expr switch
    {
        ConstExpr c => new FoldResult(c, ConstantToValue(c.Value)),
        IdentExpr id => FoldIdent(id),
        SelectExpr sel => FoldSelect(sel),
        CallExpr call => FoldCall(call),
        ListExpr list => FoldList(list),
        MapExpr map => FoldMap(map),
        StructExpr st => FoldStruct(st),
        ComprehensionExpr comp => FoldComprehension(comp),
        _ => new FoldResult(expr, null),
    };

    private FoldResult FoldIdent(IdentExpr id)
    {
        if (_boundVars.Contains(id.Name))
        {
            return new FoldResult(id, null);
        }

        if (!_knownContext.TryFind(id.Name, out CelValue value) || value is ErrorValue or UnknownValue)
        {
            return new FoldResult(id, null);
        }

        if (TryToLiteralExpr(value, id.Id, out Expr? lit))
        {
            RecordConstantType(lit.Id, value);
            return new FoldResult(lit, value);
        }

        return new FoldResult(id, value);
    }

    private FoldResult FoldSelect(SelectExpr sel)
    {
        FoldResult operand = FoldExpr(sel.Operand);
        if (operand.KnownValue is { } knownOperand && TrySelectField(knownOperand, sel.Field, sel.TestOnly, out CelValue? fieldVal))
        {
            if (TryToLiteralExpr(fieldVal, sel.Id, out Expr? lit))
            {
                RecordConstantType(lit.Id, fieldVal);
                return new FoldResult(lit, fieldVal);
            }

            return new FoldResult(sel, fieldVal);
        }

        Expr rebuilt = ReferenceEquals(operand.Expr, sel.Operand)
            ? sel
            : new SelectExpr(sel.Id, operand.Expr, sel.Field, sel.TestOnly);
        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldCall(CallExpr call)
    {
        string fn = call.Function;
        int argc = call.Args.Count;

        if (fn == "_&&_" && argc == 2)
        {
            return FoldLogicalAnd(call);
        }

        if (fn == "_||_" && argc == 2)
        {
            return FoldLogicalOr(call);
        }

        if (fn == "!_" && argc == 1)
        {
            return FoldLogicalNot(call);
        }

        if (fn == "_?_:_" && argc == 3)
        {
            return FoldTernary(call);
        }

        return FoldGeneralCall(call);
    }

    private FoldResult FoldLogicalAnd(CallExpr call)
    {
        FoldResult left = FoldExpr(call.Args[0]);
        if (left.KnownValue is BoolValue lb)
        {
            return lb.Value
                ? FoldExpr(call.Args[1])
                : MakeBoolConst(call.Id, false);
        }

        FoldResult right = FoldExpr(call.Args[1]);
        if (right.KnownValue is BoolValue rb)
        {
            return rb.Value
                ? left
                : MakeBoolConst(call.Id, false);
        }

        Expr rebuilt = ReferenceEquals(left.Expr, call.Args[0]) && ReferenceEquals(right.Expr, call.Args[1])
            ? call
            : new CallExpr(call.Id, null, "_&&_", [left.Expr, right.Expr]);
        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldLogicalOr(CallExpr call)
    {
        FoldResult left = FoldExpr(call.Args[0]);
        if (left.KnownValue is BoolValue lb)
        {
            return lb.Value
                ? MakeBoolConst(call.Id, true)
                : FoldExpr(call.Args[1]);
        }

        FoldResult right = FoldExpr(call.Args[1]);
        if (right.KnownValue is BoolValue rb)
        {
            return rb.Value
                ? MakeBoolConst(call.Id, true)
                : left;
        }

        Expr rebuilt = ReferenceEquals(left.Expr, call.Args[0]) && ReferenceEquals(right.Expr, call.Args[1])
            ? call
            : new CallExpr(call.Id, null, "_||_", [left.Expr, right.Expr]);
        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldLogicalNot(CallExpr call)
    {
        FoldResult arg = FoldExpr(call.Args[0]);
        if (arg.KnownValue is BoolValue b)
        {
            return MakeBoolConst(call.Id, !b.Value);
        }

        if (arg.Expr is CallExpr { Function: "!_", Args.Count: 1 } innerNot)
        {
            return new FoldResult(innerNot.Args[0], null);
        }

        Expr rebuilt = ReferenceEquals(arg.Expr, call.Args[0])
            ? call
            : new CallExpr(call.Id, null, "!_", [arg.Expr]);
        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldTernary(CallExpr call)
    {
        FoldResult cond = FoldExpr(call.Args[0]);
        if (cond.KnownValue is BoolValue b)
        {
            return b.Value ? FoldExpr(call.Args[1]) : FoldExpr(call.Args[2]);
        }

        FoldResult thenBranch = FoldExpr(call.Args[1]);
        FoldResult elseBranch = FoldExpr(call.Args[2]);
        Expr rebuilt = new CallExpr(call.Id, null, "_?_:_", [cond.Expr, thenBranch.Expr, elseBranch.Expr]);
        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldGeneralCall(CallExpr call)
    {
        bool allKnown = true;
        Expr? foldedTarget = null;
        if (call.Target is not null)
        {
            FoldResult targetRes = FoldExpr(call.Target);
            foldedTarget = targetRes.Expr;
            allKnown &= targetRes.IsKnown;
        }

        var foldedArgs = new Expr[call.Args.Count];
        for (int i = 0; i < call.Args.Count; i++)
        {
            FoldResult argRes = FoldExpr(call.Args[i]);
            foldedArgs[i] = argRes.Expr;
            allKnown &= argRes.IsKnown;
        }

        var rebuilt = new CallExpr(call.Id, foldedTarget, call.Function, foldedArgs);
        if (allKnown && TryEvaluateKnownExpr(rebuilt, out CelValue? evalResult))
        {
            if (TryToLiteralExpr(evalResult, call.Id, out Expr? lit))
            {
                RecordConstantType(lit.Id, evalResult);
                return new FoldResult(lit, evalResult);
            }

            return new FoldResult(rebuilt, evalResult);
        }

        return new FoldResult(rebuilt, null);
    }

    private FoldResult FoldList(ListExpr list)
    {
        var foldedElements = new Expr[list.Elements.Count];
        var knownValues = new List<CelValue>(list.Elements.Count);
        bool allKnown = true;

        for (int i = 0; i < list.Elements.Count; i++)
        {
            FoldResult elem = FoldExpr(list.Elements[i]);
            foldedElements[i] = elem.Expr;
            if (elem.KnownValue is { } elemKnown)
            {
                knownValues.Add(elemKnown);
            }
            else
            {
                allKnown = false;
            }
        }

        var rebuilt = new ListExpr(list.Id, foldedElements, list.OptionalIndices);
        return new FoldResult(rebuilt, allKnown ? ListValue.Of(knownValues) : null);
    }

    private FoldResult FoldMap(MapExpr map)
    {
        var entries = new MapEntry[map.Entries.Count];
        for (int i = 0; i < map.Entries.Count; i++)
        {
            MapEntry entry = map.Entries[i];
            FoldResult key = FoldExpr(entry.Key);
            FoldResult val = FoldExpr(entry.Value);
            entries[i] = new MapEntry(entry.Id, key.Expr, val.Expr, entry.Optional);
        }

        return new FoldResult(new MapExpr(map.Id, entries), null);
    }

    private FoldResult FoldStruct(StructExpr st)
    {
        var fields = new StructField[st.Fields.Count];
        for (int i = 0; i < st.Fields.Count; i++)
        {
            StructField field = st.Fields[i];
            FoldResult val = FoldExpr(field.Value);
            fields[i] = new StructField(field.Id, field.Name, val.Expr, field.Optional);
        }

        return new FoldResult(new StructExpr(st.Id, st.MessageName, fields), null);
    }

    private FoldResult FoldComprehension(ComprehensionExpr comp)
    {
        FoldResult iterRange = FoldExpr(comp.IterRange);
        FoldResult accuInit = FoldExpr(comp.AccuInit);

        bool addedIter = !string.IsNullOrEmpty(comp.IterVar) && _boundVars.Add(comp.IterVar);
        bool addedIter2 = !string.IsNullOrEmpty(comp.IterVar2) && _boundVars.Add(comp.IterVar2);
        bool addedAccu = !string.IsNullOrEmpty(comp.AccuVar) && _boundVars.Add(comp.AccuVar);

        FoldResult loopCond;
        FoldResult loopStep;
        FoldResult result;
        bool bodyFullyKnown;

        try
        {
            loopCond = FoldExpr(comp.LoopCondition);
            loopStep = FoldExpr(comp.LoopStep);
            result = FoldExpr(comp.Result);
            bodyFullyKnown = iterRange.IsKnown &&
                             accuInit.IsKnown &&
                             !HasUnknownFreeIdents(loopCond.Expr) &&
                             !HasUnknownFreeIdents(loopStep.Expr) &&
                             !HasUnknownFreeIdents(result.Expr);
        }
        finally
        {
            if (addedIter)
            {
                _boundVars.Remove(comp.IterVar);
            }

            if (addedIter2 && comp.IterVar2 is not null)
            {
                _boundVars.Remove(comp.IterVar2);
            }

            if (addedAccu)
            {
                _boundVars.Remove(comp.AccuVar);
            }
        }

        var rebuilt = new ComprehensionExpr(
            comp.Id,
            comp.IterVar,
            comp.IterVar2,
            iterRange.Expr,
            comp.AccuVar,
            accuInit.Expr,
            loopCond.Expr,
            loopStep.Expr,
            result.Expr);

        if (bodyFullyKnown && TryEvaluateKnownExpr(rebuilt, out CelValue? evalResult))
        {
            if (TryToLiteralExpr(evalResult, comp.Id, out Expr? lit))
            {
                RecordConstantType(lit.Id, evalResult);
                return new FoldResult(lit, evalResult);
            }

            return new FoldResult(rebuilt, evalResult);
        }

        return new FoldResult(rebuilt, null);
    }

    private bool HasUnknownFreeIdents(Expr expr)
    {
        foreach (Expr node in AstTools.DescendantsAndSelf(expr))
        {
            if (node is IdentExpr id && !_boundVars.Contains(id.Name))
            {
                if (!_knownContext.TryFind(id.Name, out CelValue val) || val is ErrorValue or UnknownValue)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryEvaluateKnownExpr(Expr expr, [NotNullWhen(true)] out CelValue? result)
    {
        try
        {
            var subAst = new CelAbstractSyntax(expr, _sourceAst.SourceInfo);
            CelProgram program = _env.Program(subAst);
            result = program.Eval(_knownContext);
            return result is not ErrorValue and not UnknownValue;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            result = null;
            return false;
        }
    }

    private FoldResult MakeBoolConst(long id, bool value)
    {
        var expr = new ConstExpr(id, CelConstant.Of(value));
        BoolValue celVal = BoolValue.Of(value);
        RecordConstantType(id, celVal);
        return new FoldResult(expr, celVal);
    }

    private void RecordConstantType(long id, CelValue value)
    {
        if (_typeMap is not null)
        {
            _typeMap[id] = value.Type;
        }
    }

    private bool TryToLiteralExpr(CelValue value, long id, [NotNullWhen(true)] out Expr? expr)
    {
        switch (value)
        {
            case NullValue:
                expr = new ConstExpr(id, CelConstant.Null);
                return true;
            case BoolValue b:
                expr = new ConstExpr(id, CelConstant.Of(b.Value));
                return true;
            case IntValue i:
                expr = new ConstExpr(id, CelConstant.Of(i.Value));
                return true;
            case UintValue u:
                expr = new ConstExpr(id, CelConstant.OfUint(u.Value));
                return true;
            case DoubleValue d:
                expr = new ConstExpr(id, CelConstant.Of(d.Value));
                return true;
            case StringValue s:
                expr = new ConstExpr(id, CelConstant.Of(s.Value));
                return true;
            case BytesValue by:
                expr = new ConstExpr(id, CelConstant.Of(by.Span.ToArray()));
                return true;
            case IIterableValue iterable when value.Type.Kind == CelTypeKind.List:
                return TryConvertListLiteral(iterable, id, out expr);
            default:
                expr = null;
                return false;
        }
    }

    private bool TryConvertListLiteral(IIterableValue iterable, long id, [NotNullWhen(true)] out Expr? expr)
    {
        var elements = new List<Expr>();
        foreach (CelValue item in iterable.Iterate())
        {
            long elemId = _nextId++;
            if (!TryToLiteralExpr(item, elemId, out Expr? elemExpr))
            {
                expr = null;
                return false;
            }

            RecordConstantType(elemId, item);
            elements.Add(elemExpr);
        }

        expr = new ListExpr(id, elements, []);
        return true;
    }

    private static bool TrySelectField(CelValue target, string field, bool testOnly, [NotNullWhen(true)] out CelValue? result)
    {
        if (target is IStructValue sv)
        {
            result = testOnly ? sv.HasField(field) : sv.GetField(field);
            return result is not ErrorValue and not UnknownValue;
        }

        if (target is MapValue mv)
        {
            var key = StringValue.Of(field);
            result = testOnly ? mv.Contains(key) : mv.Get(key);
            return result is not ErrorValue and not UnknownValue;
        }

        if (!testOnly && target is IIndexerValue indexer)
        {
            result = indexer.Get(StringValue.Of(field));
            return result is not ErrorValue and not UnknownValue;
        }

        if (testOnly && target is IContainsTester contains)
        {
            result = contains.Contains(StringValue.Of(field));
            return result is not ErrorValue and not UnknownValue;
        }

        result = null;
        return false;
    }

    private static CelValue ConstantToValue(CelConstant c) => c.Kind switch
    {
        ConstantKind.Null => NullValue.Instance,
        ConstantKind.Bool => BoolValue.Of(c.BoolValue),
        ConstantKind.Int => IntValue.Of(c.IntValue),
        ConstantKind.Uint => UintValue.Of(c.UintValue),
        ConstantKind.Double => DoubleValue.Of(c.DoubleValue),
        ConstantKind.String => StringValue.Of(c.StringValue),
        ConstantKind.Bytes => BytesValue.Of(c.BytesValue),
        _ => NullValue.Instance,
    };
}
