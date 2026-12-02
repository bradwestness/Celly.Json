using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Celly.Ast;
using Celly.Parsing;

namespace Celly.Json.Query;

/// <summary>
/// Translates CEL expressions (<see cref="CelAbstractSyntax"/>) into strongly-typed
/// <see cref="Expression{TDelegate}"/> (<c>Expression&lt;Func&lt;T, bool&gt;&gt;</c>) trees compatible with
/// Entity Framework Core (including <c>ToJson()</c> owned JSON columns), Cosmos LINQ, MongoDB LINQ,
/// Marten, and LINQ-to-Objects — with zero ORM dependencies.
/// </summary>
public static class CelLinqExpressionTranslator
{
    internal const string AotMessage =
        "LINQ expression tree construction uses reflection to bind CLR properties and generic Enumerable methods.";

    /// <summary>
    /// Parses (and optionally type-checks) a CEL expression and translates it into a LINQ predicate
    /// <see cref="Expression{TDelegate}"/> for <typeparamref name="T"/>.
    /// Uses <see cref="CelQueryCache.Default"/> by default; pass <see cref="CelQueryCache.Disabled"/> to opt out.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static Expression<Func<T, bool>> Translate<T>(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateLinq(
            expression, env, stripRootVariable, policy, mapping);

    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    internal static Expression<Func<T, bool>> TranslateCore<T>(
        string expression,
        CelEnv? env,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelLinqMapping<T>? mapping)
    {
        CelAbstractSyntax ast = ParseAndCheck(expression, env);
        return Translate(ast, stripRootVariable, policy, mapping);
    }

    /// <summary>
    /// Translates a parsed or checked <see cref="CelAbstractSyntax"/> into a LINQ predicate
    /// <see cref="Expression{TDelegate}"/> for <typeparamref name="T"/>.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static Expression<Func<T, bool>> Translate<T>(
        CelAbstractSyntax ast,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        policy?.Validate(ast, stripRootVariable);

        ParameterExpression rootParam = Expression.Parameter(typeof(T), "x");
        var ctx = new TranslationContext(rootParam, stripRootVariable, mapping);
        Expression body = ctx.TranslateExpr(ast.Expr);
        body = EnsureBoolean(body);
        return Expression.Lambda<Func<T, bool>>(body, rootParam);
    }

    /// <summary>
    /// Parses (and optionally type-checks) a CEL key expression and translates it into a strongly-typed
    /// LINQ key-selector <see cref="LambdaExpression"/> (<c>Expression&lt;Func&lt;T, TKey&gt;&gt;</c>).
    /// Uses <see cref="CelQueryCache.Default"/> by default; pass <see cref="CelQueryCache.Disabled"/> to opt out.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static LambdaExpression TranslateKeySelector<T>(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateKeySelector(
            expression, env, stripRootVariable, policy, mapping);

    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    internal static LambdaExpression TranslateKeySelectorCore<T>(
        string expression,
        CelEnv? env,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelLinqMapping<T>? mapping)
    {
        CelAbstractSyntax ast = ParseAndCheck(expression, env);
        return TranslateKeySelector(ast, stripRootVariable, policy, mapping);
    }

    /// <summary>
    /// Translates a parsed or checked <see cref="CelAbstractSyntax"/> into a strongly-typed
    /// LINQ key-selector <see cref="LambdaExpression"/> (<c>Expression&lt;Func&lt;T, TKey&gt;&gt;</c>).
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static LambdaExpression TranslateKeySelector<T>(
        CelAbstractSyntax ast,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        policy?.Validate(ast, stripRootVariable);

        ParameterExpression rootParam = Expression.Parameter(typeof(T), "x");
        var ctx = new TranslationContext(rootParam, stripRootVariable, mapping);
        Expression body = ctx.TranslateExpr(ast.Expr);
        Type delegateType = typeof(Func<,>).MakeGenericType(typeof(T), body.Type);
        return Expression.Lambda(delegateType, body, rootParam);
    }

    /// <summary>
    /// Filters an <see cref="IQueryable{T}"/> using a CEL expression translated to a LINQ expression tree.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IQueryable<T> WhereCel<T>(
        this IQueryable<T> source,
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Expression<Func<T, bool>> predicate = Translate(expression, env, stripRootVariable, policy, mapping, cache);
        return source.Where(predicate);
    }

    /// <summary>
    /// Filters an <see cref="IQueryable{T}"/> using a pre-parsed <see cref="CelAbstractSyntax"/>.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IQueryable<T> WhereCel<T>(
        this IQueryable<T> source,
        CelAbstractSyntax ast,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Expression<Func<T, bool>> predicate = Translate(ast, stripRootVariable, policy, mapping);
        return source.Where(predicate);
    }

    /// <summary>
    /// Sorts an <see cref="IQueryable{T}"/> using one or more comma-separated CEL expressions
    /// with optional <c>asc</c> / <c>desc</c> modifiers (Google AIP-160 style, e.g., <c>"user.age desc, total asc"</c>).
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IOrderedQueryable<T> OrderByCel<T>(
        this IQueryable<T> source,
        string orderBy,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<CelOrderByClause> clauses = CelOrderByParser.Parse(orderBy);

        IOrderedQueryable<T> ordered = ApplyOrderBy(source, clauses[0].Expression, clauses[0].Descending, isThenBy: false, env, stripRootVariable, policy, mapping, cache);
        for (int i = 1; i < clauses.Count; i++)
        {
            ordered = ApplyOrderBy(ordered, clauses[i].Expression, clauses[i].Descending, isThenBy: true, env, stripRootVariable, policy, mapping, cache);
        }

        return ordered;
    }

    /// <summary>
    /// Sorts an <see cref="IQueryable{T}"/> in descending order using a CEL key expression.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IOrderedQueryable<T> OrderByDescendingCel<T>(
        this IQueryable<T> source,
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ApplyOrderBy(source, expression, descending: true, isThenBy: false, env, stripRootVariable, policy, mapping, cache);
    }

    /// <summary>
    /// Performs a subsequent ordering on an <see cref="IOrderedQueryable{T}"/> using one or more
    /// comma-separated CEL expressions with optional <c>asc</c> / <c>desc</c> modifiers.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IOrderedQueryable<T> ThenByCel<T>(
        this IOrderedQueryable<T> source,
        string orderBy,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<CelOrderByClause> clauses = CelOrderByParser.Parse(orderBy);

        IOrderedQueryable<T> ordered = source;
        foreach (CelOrderByClause clause in clauses)
        {
            ordered = ApplyOrderBy(ordered, clause.Expression, clause.Descending, isThenBy: true, env, stripRootVariable, policy, mapping, cache);
        }

        return ordered;
    }

    /// <summary>
    /// Performs a subsequent descending ordering on an <see cref="IOrderedQueryable{T}"/> using a CEL key expression.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static IOrderedQueryable<T> ThenByDescendingCel<T>(
        this IOrderedQueryable<T> source,
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelLinqMapping<T>? mapping = null,
        CelQueryCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ApplyOrderBy(source, expression, descending: true, isThenBy: true, env, stripRootVariable, policy, mapping, cache);
    }

    private static CelAbstractSyntax ParseAndCheck(string expression, CelEnv? env)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        ParseResult parsed = effectiveEnv.Parse(expression);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new CelQueryTranslationException($"CEL parse error: {string.Join("; ", parsed.Issues)}");
        }

        if (env is not null && env.Settings.Declarations.Count > 0)
        {
            var check = env.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new CelQueryTranslationException($"CEL type check error: {string.Join("; ", check.Issues)}");
            }
        }

        return parsed.Ast;
    }

    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    private static IOrderedQueryable<T> ApplyOrderBy<T>(
        IQueryable<T> source,
        string expression,
        bool descending,
        bool isThenBy,
        CelEnv? env,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelLinqMapping<T>? mapping,
        CelQueryCache? cache)
    {
        LambdaExpression keySelector = TranslateKeySelector(expression, env, stripRootVariable, policy, mapping, cache);
        CelLinqMetadataCache.OrderByMethods methods = CelLinqMetadataCache.GetOrderByMethods(typeof(T), keySelector.ReturnType);

        MethodInfo method = (isThenBy, descending) switch
        {
            (false, false) => methods.OrderBy,
            (false, true) => methods.OrderByDescending,
            (true, false) => methods.ThenBy,
            (true, true) => methods.ThenByDescending,
        };

        MethodCallExpression call = Expression.Call(method, source.Expression, Expression.Quote(keySelector));
        return (IOrderedQueryable<T>)source.Provider.CreateQuery<T>(call);
    }

    private static Expression EnsureBoolean(Expression expr)
    {
        if (expr.Type == typeof(bool))
        {
            return expr;
        }

        if (expr.Type == typeof(bool?))
        {
            return Expression.Equal(expr, Expression.Constant(true, typeof(bool?)));
        }

        throw new CelQueryTranslationException($"Expected boolean expression, got '{expr.Type.Name}'.");
    }

    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    private sealed class TranslationContext(
        ParameterExpression rootParam,
        string? stripRootVariable,
        ICelLinqFieldResolver? mapping)
    {
        private readonly ParameterExpression _rootParam = rootParam;
        private readonly string? _stripRootVariable = stripRootVariable;
        private readonly ICelLinqFieldResolver? _mapping = mapping;
        private readonly Dictionary<string, ParameterExpression> _scopes = new(StringComparer.Ordinal);

        public Expression TranslateExpr(Expr expr)
        {
            return expr switch
            {
                ConstExpr c => TranslateConstant(c.Value),
                IdentExpr id => TranslateIdent(id),
                SelectExpr sel => TranslateSelect(sel),
                CallExpr call => TranslateCall(call),
                ComprehensionExpr comp => TranslateComprehension(comp),
                _ => throw new CelQueryTranslationException($"Unsupported CEL expression node '{expr.GetType().Name}' for LINQ translation."),
            };
        }

        private static ConstantExpression TranslateConstant(CelConstant c) => c.Kind switch
        {
            ConstantKind.Null => Expression.Constant(null, typeof(object)),
            ConstantKind.Bool => Expression.Constant(c.BoolValue, typeof(bool)),
            ConstantKind.Int => Expression.Constant(c.IntValue, typeof(long)),
            ConstantKind.Uint => Expression.Constant(c.UintValue, typeof(ulong)),
            ConstantKind.Double => Expression.Constant(c.DoubleValue, typeof(double)),
            ConstantKind.String => Expression.Constant(c.StringValue, typeof(string)),
            _ => throw new CelQueryTranslationException($"Unsupported CEL constant kind '{c.Kind}' for LINQ translation."),
        };

        private Expression TranslateIdent(IdentExpr id)
        {
            if (_scopes.TryGetValue(id.Name, out ParameterExpression? scoped))
            {
                return scoped;
            }

            if (_stripRootVariable is not null && string.Equals(id.Name, _stripRootVariable, StringComparison.Ordinal))
            {
                return _rootParam;
            }

            if (_mapping is not null)
            {
                if (_mapping.TryResolve(id.Name, _rootParam, out Expression? mapped))
                {
                    return mapped;
                }

                if (!_mapping.AllowUnmapped)
                {
                    throw new CelQueryTranslationException($"Field '{id.Name}' is not mapped in CelLinqMapping.");
                }
            }

            return BindProperty(_rootParam, id.Name);
        }

        private Expression TranslateSelect(SelectExpr sel)
        {
            if (_mapping is not null && TryExtractRootPath(sel, out string? fullPath) && fullPath is not null)
            {
                if (_mapping.TryResolve(fullPath, _rootParam, out Expression? mapped))
                {
                    return sel.TestOnly ? BuildPresenceCheck(mapped) : mapped;
                }

                if (!_mapping.AllowUnmapped)
                {
                    throw new CelQueryTranslationException($"Field '{fullPath}' is not mapped in CelLinqMapping.");
                }
            }

            Expression target = TranslateExpr(sel.Operand);
            Expression member = BindProperty(target, sel.Field);
            return sel.TestOnly ? BuildPresenceCheck(member) : member;
        }

        private static Expression BuildPresenceCheck(Expression member)
        {
            if (!member.Type.IsValueType || Nullable.GetUnderlyingType(member.Type) is not null)
            {
                return Expression.NotEqual(member, Expression.Constant(null, member.Type));
            }

            return Expression.Constant(true);
        }

        private bool TryExtractRootPath(Expr expr, out string? path)
        {
            var segments = new List<string>();
            if (!CollectRootSegments(expr, segments))
            {
                path = null;
                return false;
            }

            path = segments.Count == 0 ? null : string.Join('.', segments);
            return true;
        }

        private bool CollectRootSegments(Expr expr, List<string> segments)
        {
            switch (expr)
            {
                case IdentExpr id:
                    if (_scopes.ContainsKey(id.Name))
                    {
                        return false;
                    }

                    if (_stripRootVariable is not null && string.Equals(id.Name, _stripRootVariable, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    segments.Add(id.Name);
                    return true;

                case SelectExpr sel:
                    if (!CollectRootSegments(sel.Operand, segments))
                    {
                        return false;
                    }

                    segments.Add(sel.Field);
                    return true;

                default:
                    return false;
            }
        }

        private Expression TranslateCall(CallExpr call)
        {
            string fn = call.Function;
            int argc = call.Args.Count;

            return fn switch
            {
                "_&&_" when argc == 2 => Expression.AndAlso(EnsureBoolean(TranslateExpr(call.Args[0])), EnsureBoolean(TranslateExpr(call.Args[1]))),
                "_||_" when argc == 2 => Expression.OrElse(EnsureBoolean(TranslateExpr(call.Args[0])), EnsureBoolean(TranslateExpr(call.Args[1]))),
                "!_" when argc == 1 => Expression.Not(EnsureBoolean(TranslateExpr(call.Args[0]))),
                "_==_" or "_!=_" or "_<_" or "_<=_" or "_>_" or "_>=_" when argc == 2 => TranslateComparison(fn, call.Args[0], call.Args[1]),
                "_+_" or "_-_" or "_*_" or "_/_" or "_%_" when argc == 2 => TranslateArithmetic(fn, call.Args[0], call.Args[1]),
                "-_" when argc == 1 => Expression.Negate(TranslateExpr(call.Args[0])),
                "_?_:_" when argc == 3 => TranslateConditional(call.Args[0], call.Args[1], call.Args[2]),
                "_[_]" when argc == 2 && call.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } keyConst => BindProperty(TranslateExpr(call.Args[0]), keyConst.Value.StringValue),
                "@in" when argc == 2 => TranslateIn(call.Args[0], call.Args[1]),
                "startsWith" or "endsWith" or "contains" or "startsWithIgnoreCase" or "endsWithIgnoreCase" or "containsIgnoreCase" or "matches" => TranslateStringMethod(fn, call),
                "lowerAscii" or "toLower" => TranslateStringLower(call),
                "size" => TranslateSize(TranslateExpr(call.Target ?? (argc == 1 ? call.Args[0] : throw new CelQueryTranslationException("Invalid 'size' call.")))),
                "timestamp" when call.Target is null && argc == 1 && call.Args[0] is ConstExpr { Value.Kind: ConstantKind.String } tsConst => TranslateTimestamp(tsConst.Value.StringValue),
                _ => throw new CelQueryTranslationException($"Unsupported CEL function '{fn}' for LINQ translation."),
            };
        }

        private BinaryExpression TranslateComparison(string fn, Expr leftAst, Expr rightAst)
        {
            Expression left = TranslateExpr(leftAst);
            Expression right = TranslateExpr(rightAst);
            (left, right) = CelLinqScalarCoercer.AlignTypes(left, right);

            if (fn is "_<_" or "_<=_" or "_>_" or "_>=_")
            {
                Type nonNullType = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
                if (nonNullType.IsEnum)
                {
                    Type underlying = Enum.GetUnderlyingType(nonNullType);
                    Type numericType = Nullable.GetUnderlyingType(left.Type) is not null
                        ? typeof(Nullable<>).MakeGenericType(underlying)
                        : underlying;
                    left = CelLinqScalarCoercer.ConvertToTargetType(left, numericType);
                    right = CelLinqScalarCoercer.ConvertToTargetType(right, numericType);
                }
            }

            return fn switch
            {
                "_==_" => Expression.Equal(left, right),
                "_!=_" => Expression.NotEqual(left, right),
                "_<_" => Expression.LessThan(left, right),
                "_<=_" => Expression.LessThanOrEqual(left, right),
                "_>_" => Expression.GreaterThan(left, right),
                "_>=_" => Expression.GreaterThanOrEqual(left, right),
                _ => throw new InvalidOperationException(),
            };
        }

        private BinaryExpression TranslateArithmetic(string fn, Expr leftAst, Expr rightAst)
        {
            Expression left = TranslateExpr(leftAst);
            Expression right = TranslateExpr(rightAst);
            (left, right) = CelLinqScalarCoercer.AlignTypes(left, right);

            return fn switch
            {
                "_+_" => Expression.Add(left, right),
                "_-_" => Expression.Subtract(left, right),
                "_*_" => Expression.Multiply(left, right),
                "_/_" => Expression.Divide(left, right),
                "_%_" => Expression.Modulo(left, right),
                _ => throw new InvalidOperationException(),
            };
        }

        private ConditionalExpression TranslateConditional(Expr condAst, Expr trueAst, Expr falseAst)
        {
            Expression cond = EnsureBoolean(TranslateExpr(condAst));
            Expression whenTrue = TranslateExpr(trueAst);
            Expression whenFalse = TranslateExpr(falseAst);
            (whenTrue, whenFalse) = CelLinqScalarCoercer.AlignTypes(whenTrue, whenFalse);
            return Expression.Condition(cond, whenTrue, whenFalse);
        }

        private MethodCallExpression TranslateStringMethod(string fn, CallExpr call)
        {
            Expr targetAst = call.Target ?? (call.Args.Count == 2 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{fn}' call."));
            Expr argAst = call.Target is not null ? call.Args[0] : call.Args[1];

            Expression target = TranslateExpr(targetAst);
            Expression arg = TranslateExpr(argAst);

            if (fn == "matches")
            {
                return Expression.Call(CelLinqMetadataCache.RegexIsMatch, target, arg);
            }

            if (fn is "startsWithIgnoreCase" or "endsWithIgnoreCase" or "containsIgnoreCase")
            {
                target = Expression.Call(target, CelLinqMetadataCache.StringToLower);
                arg = Expression.Call(arg, CelLinqMetadataCache.StringToLower);
            }

            MethodInfo method = fn switch
            {
                "startsWith" or "startsWithIgnoreCase" => CelLinqMetadataCache.StringStartsWith,
                "endsWith" or "endsWithIgnoreCase" => CelLinqMetadataCache.StringEndsWith,
                "contains" or "containsIgnoreCase" => CelLinqMetadataCache.StringContains,
                _ => throw new InvalidOperationException(),
            };

            return Expression.Call(target, method, arg);
        }

        private MethodCallExpression TranslateStringLower(CallExpr call)
        {
            Expr targetAst = call.Target ?? (call.Args.Count == 1 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{call.Function}' call."));
            return Expression.Call(TranslateExpr(targetAst), CelLinqMetadataCache.StringToLower);
        }

        private static ConstantExpression TranslateTimestamp(string literal)
        {
            if (!DateTimeOffset.TryParse(
                    literal,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset dto))
            {
                throw new CelQueryTranslationException($"Invalid ISO-8601 timestamp literal '{literal}'.");
            }

            return Expression.Constant(dto, typeof(DateTimeOffset));
        }

        private Expression TranslateIn(Expr needleAst, Expr haystackAst)
        {
            // Case 1: field in ['a', 'b'] -> list.Contains(field)
            if (haystackAst is ListExpr listExpr)
            {
                if (listExpr.Elements.Count == 0)
                {
                    return Expression.Constant(false);
                }

                Expression needle = TranslateExpr(needleAst);
                Type elemType = needle.Type;
                CelLinqMetadataCache.ElementMethods methods = CelLinqMetadataCache.GetElementMethods(elemType);
                var list = (IList)(Activator.CreateInstance(methods.ListType, listExpr.Elements.Count)
                    ?? throw new CelQueryTranslationException($"Failed to instantiate list type '{methods.ListType.Name}'."));

                foreach (Expr el in listExpr.Elements)
                {
                    if (el is not ConstExpr c)
                    {
                        throw new CelQueryTranslationException("LINQ 'in' list literal requires constant elements.");
                    }

                    object? raw = CelLinqScalarCoercer.ExtractConstantObject(c.Value);
                    list.Add(CelLinqScalarCoercer.ConvertValue(raw, elemType));
                }

                return Expression.Call(methods.ContainsMethod, Expression.Constant(list, methods.ListType), needle);
            }

            // Case 2: value in collectionProp -> collectionProp.Contains(value)
            Expression haystack = TranslateExpr(haystackAst);
            Type collectionElemType = CelLinqMetadataCache.GetTypeMetadata(haystack.Type).EnumerableElementType
                ?? throw new CelQueryTranslationException($"Cannot translate 'in' over non-enumerable type '{haystack.Type.Name}'.");

            Expression needleExpr = TranslateExpr(needleAst);
            needleExpr = CelLinqScalarCoercer.ConvertToTargetType(needleExpr, collectionElemType);

            CelLinqMetadataCache.ElementMethods haystackMethods = CelLinqMetadataCache.GetElementMethods(collectionElemType);
            return Expression.Call(haystackMethods.ContainsMethod, haystack, needleExpr);
        }

        private static Expression TranslateSize(Expression target)
        {
            if (target.Type == typeof(string))
            {
                return Expression.Property(target, CelLinqMetadataCache.StringLength);
            }

            if (target.Type.IsArray)
            {
                return Expression.ArrayLength(target);
            }

            CelLinqMetadataCache.TypeMetadata metadata = CelLinqMetadataCache.GetTypeMetadata(target.Type);
            if (metadata.CountProperty is not null)
            {
                return Expression.Property(target, metadata.CountProperty);
            }

            if (metadata.EnumerableElementType is not null)
            {
                return Expression.Call(CelLinqMetadataCache.GetElementMethods(metadata.EnumerableElementType).CountMethod, target);
            }

            throw new CelQueryTranslationException($"Cannot translate size() on type '{target.Type.Name}'.");
        }

        private MethodCallExpression TranslateComprehension(ComprehensionExpr comp)
        {
            bool isExists = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: false } }
                && comp.LoopStep is CallExpr { Function: "_||_", Args.Count: 2 };

            bool isAll = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: true } }
                && comp.LoopStep is CallExpr { Function: "_&&_", Args.Count: 2 };

            if (!isExists && !isAll)
            {
                throw new CelQueryTranslationException("Only exists() and all() comprehensions are supported in LINQ translation.");
            }

            Expression range = TranslateExpr(comp.IterRange);
            Type elemType = CelLinqMetadataCache.GetTypeMetadata(range.Type).EnumerableElementType
                ?? throw new CelQueryTranslationException($"Comprehension target '{range.Type.Name}' is not enumerable.");

            var stepCall = (CallExpr)comp.LoopStep;
            Expr predicateAst = stepCall.Args[0] is IdentExpr id0 && string.Equals(id0.Name, comp.AccuVar, StringComparison.Ordinal)
                ? stepCall.Args[1]
                : stepCall.Args[0];

            ParameterExpression iterParam = Expression.Parameter(elemType, comp.IterVar);
            ParameterExpression? previous = _scopes.TryGetValue(comp.IterVar, out ParameterExpression? existing) ? existing : null;
            _scopes[comp.IterVar] = iterParam;

            try
            {
                Expression predBody = EnsureBoolean(TranslateExpr(predicateAst));
                LambdaExpression lambda = Expression.Lambda(predBody, iterParam);
                CelLinqMetadataCache.ElementMethods methods = CelLinqMetadataCache.GetElementMethods(elemType);
                MethodInfo method = isExists ? methods.AnyMethod : methods.AllMethod;
                return Expression.Call(method, range, lambda);
            }
            finally
            {
                if (previous is not null)
                {
                    _scopes[comp.IterVar] = previous;
                }
                else
                {
                    _scopes.Remove(comp.IterVar);
                }
            }
        }

        private static MemberExpression BindProperty(Expression target, string name)
        {
            Type targetType = target.Type;
            PropertyInfo? prop = CelLinqMetadataCache.GetTypeMetadata(targetType).TryBindProperty(name);
            if (prop is not null)
            {
                return Expression.Property(target, prop);
            }

            throw new CelQueryTranslationException($"Property '{name}' was not found on CLR type '{targetType.Name}'.");
        }
    }
}
