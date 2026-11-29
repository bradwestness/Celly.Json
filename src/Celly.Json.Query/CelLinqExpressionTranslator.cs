using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization;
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
    private const string AotMessage =
        "LINQ expression tree construction uses reflection to bind CLR properties and generic Enumerable methods.";

    private static readonly PropertyInfo s_stringLength = typeof(string).GetProperty(nameof(string.Length))!;
    private static readonly MethodInfo s_stringStartsWith = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!;
    private static readonly MethodInfo s_stringEndsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string)])!;
    private static readonly MethodInfo s_stringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;

    private static readonly MethodInfo s_enumerableAny2 = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Enumerable.Any) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_enumerableAll = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Enumerable.All) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_enumerableContains = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_enumerableCount = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 1);

    private static readonly ConcurrentDictionary<Type, TypeMetadata> s_typeCache = new();
    private static readonly ConcurrentDictionary<Type, ElementMethods> s_elementMethodsCache = new();

    /// <summary>
    /// Parses (and optionally type-checks) a CEL expression and translates it into a LINQ predicate
    /// <see cref="Expression{TDelegate}"/> for <typeparamref name="T"/>.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static Expression<Func<T, bool>> Translate<T>(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null)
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

        return Translate<T>(parsed.Ast, stripRootVariable);
    }

    /// <summary>
    /// Translates a parsed or checked <see cref="CelAbstractSyntax"/> into a LINQ predicate
    /// <see cref="Expression{TDelegate}"/> for <typeparamref name="T"/>.
    /// </summary>
    [RequiresUnreferencedCode(AotMessage)]
    [RequiresDynamicCode(AotMessage)]
    public static Expression<Func<T, bool>> Translate<T>(
        CelAbstractSyntax ast,
        string? stripRootVariable = null)
    {
        ArgumentNullException.ThrowIfNull(ast);

        ParameterExpression rootParam = Expression.Parameter(typeof(T), "x");
        var ctx = new TranslationContext(rootParam, stripRootVariable);
        Expression body = ctx.TranslateExpr(ast.Expr);
        body = EnsureBoolean(body);
        return Expression.Lambda<Func<T, bool>>(body, rootParam);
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
        string? stripRootVariable = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Expression<Func<T, bool>> predicate = Translate<T>(expression, env, stripRootVariable);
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
        string? stripRootVariable = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Expression<Func<T, bool>> predicate = Translate<T>(ast, stripRootVariable);
        return source.Where(predicate);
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
    private sealed class TranslationContext(ParameterExpression rootParam, string? stripRootVariable)
    {
        private readonly ParameterExpression _rootParam = rootParam;
        private readonly string? _stripRootVariable = stripRootVariable;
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

            return BindProperty(_rootParam, id.Name);
        }

        private Expression TranslateSelect(SelectExpr sel)
        {
            Expression target = TranslateExpr(sel.Operand);
            Expression member = BindProperty(target, sel.Field);

            if (sel.TestOnly)
            {
                if (!member.Type.IsValueType || Nullable.GetUnderlyingType(member.Type) is not null)
                {
                    return Expression.NotEqual(member, Expression.Constant(null, member.Type));
                }

                return Expression.Constant(true);
            }

            return member;
        }

        private Expression TranslateCall(CallExpr call)
        {
            string fn = call.Function;

            if (fn == "_&&_" && call.Args.Count == 2)
            {
                return Expression.AndAlso(EnsureBoolean(TranslateExpr(call.Args[0])), EnsureBoolean(TranslateExpr(call.Args[1])));
            }

            if (fn == "_||_" && call.Args.Count == 2)
            {
                return Expression.OrElse(EnsureBoolean(TranslateExpr(call.Args[0])), EnsureBoolean(TranslateExpr(call.Args[1])));
            }

            if (fn == "!_" && call.Args.Count == 1)
            {
                return Expression.Not(EnsureBoolean(TranslateExpr(call.Args[0])));
            }

            if (fn is "_==_" or "_!=_" or "_<_" or "_<=_" or "_>_" or "_>=_" && call.Args.Count == 2)
            {
                Expression left = TranslateExpr(call.Args[0]);
                Expression right = TranslateExpr(call.Args[1]);
                (left, right) = AlignTypes(left, right);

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

            if (fn is "_+_" or "_-_" or "_*_" or "_/_" or "_%_" && call.Args.Count == 2)
            {
                Expression left = TranslateExpr(call.Args[0]);
                Expression right = TranslateExpr(call.Args[1]);
                (left, right) = AlignTypes(left, right);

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

            if (fn == "-_" && call.Args.Count == 1)
            {
                return Expression.Negate(TranslateExpr(call.Args[0]));
            }

            if (fn == "_?_:_" && call.Args.Count == 3)
            {
                Expression cond = EnsureBoolean(TranslateExpr(call.Args[0]));
                Expression whenTrue = TranslateExpr(call.Args[1]);
                Expression whenFalse = TranslateExpr(call.Args[2]);
                (whenTrue, whenFalse) = AlignTypes(whenTrue, whenFalse);
                return Expression.Condition(cond, whenTrue, whenFalse);
            }

            if (fn == "_[_]" && call.Args.Count == 2 && call.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } keyConst)
            {
                Expression target = TranslateExpr(call.Args[0]);
                return BindProperty(target, keyConst.Value.StringValue);
            }

            if (fn == "@in" && call.Args.Count == 2)
            {
                return TranslateIn(call.Args[0], call.Args[1]);
            }

            if (fn is "startsWith" or "endsWith" or "contains")
            {
                Expr targetAst = call.Target ?? (call.Args.Count == 2 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{fn}' call."));
                Expr argAst = call.Target is not null ? call.Args[0] : call.Args[1];

                Expression target = TranslateExpr(targetAst);
                Expression arg = TranslateExpr(argAst);
                MethodInfo method = fn switch
                {
                    "startsWith" => s_stringStartsWith,
                    "endsWith" => s_stringEndsWith,
                    "contains" => s_stringContains,
                    _ => throw new InvalidOperationException(),
                };

                return Expression.Call(target, method, arg);
            }

            if (fn == "size")
            {
                Expr targetAst = call.Target ?? (call.Args.Count == 1 ? call.Args[0] : throw new CelQueryTranslationException("Invalid 'size' call."));
                return TranslateSize(TranslateExpr(targetAst));
            }

            throw new CelQueryTranslationException($"Unsupported CEL function '{fn}' for LINQ translation.");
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
                ElementMethods methods = GetElementMethods(elemType);
                var list = (IList)Activator.CreateInstance(methods.ListType, listExpr.Elements.Count)!;

                foreach (Expr el in listExpr.Elements)
                {
                    if (el is not ConstExpr c)
                    {
                        throw new CelQueryTranslationException("LINQ 'in' list literal requires constant elements.");
                    }

                    object? raw = ExtractConstantObject(c.Value);
                    list.Add(ConvertValue(raw, elemType));
                }

                return Expression.Call(methods.ContainsMethod, Expression.Constant(list, methods.ListType), needle);
            }

            // Case 2: value in collectionProp -> collectionProp.Contains(value)
            Expression haystack = TranslateExpr(haystackAst);
            Type collectionElemType = GetTypeMetadata(haystack.Type).EnumerableElementType
                ?? throw new CelQueryTranslationException($"Cannot translate 'in' over non-enumerable type '{haystack.Type.Name}'.");

            Expression needleExpr = TranslateExpr(needleAst);
            needleExpr = ConvertToTargetType(needleExpr, collectionElemType);

            ElementMethods haystackMethods = GetElementMethods(collectionElemType);
            return Expression.Call(haystackMethods.ContainsMethod, haystack, needleExpr);
        }

        private static Expression TranslateSize(Expression target)
        {
            if (target.Type == typeof(string))
            {
                return Expression.Property(target, s_stringLength);
            }

            if (target.Type.IsArray)
            {
                return Expression.ArrayLength(target);
            }

            TypeMetadata metadata = GetTypeMetadata(target.Type);
            if (metadata.CountProperty is not null)
            {
                return Expression.Property(target, metadata.CountProperty);
            }

            if (metadata.EnumerableElementType is not null)
            {
                return Expression.Call(GetElementMethods(metadata.EnumerableElementType).CountMethod, target);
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
            Type elemType = GetTypeMetadata(range.Type).EnumerableElementType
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
                ElementMethods methods = GetElementMethods(elemType);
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
            PropertyInfo? prop = GetTypeMetadata(targetType).TryBindProperty(name);
            if (prop is not null)
            {
                return Expression.Property(target, prop);
            }

            throw new CelQueryTranslationException($"Property '{name}' was not found on CLR type '{targetType.Name}'.");
        }

        private static (Expression Left, Expression Right) AlignTypes(Expression left, Expression right)
        {
            if (left.Type == right.Type)
            {
                return (left, right);
            }

            // Null constant on either side
            if (right is ConstantExpression { Value: null })
            {
                return (left, Expression.Constant(null, left.Type));
            }

            if (left is ConstantExpression { Value: null })
            {
                return (Expression.Constant(null, right.Type), right);
            }

            // Prefer converting a constant literal to match the property's exact CLR type (keeps EF Core SQL index-friendly)
            if (right is ConstantExpression rc)
            {
                return (left, Expression.Constant(ConvertValue(rc.Value, left.Type), left.Type));
            }

            if (left is ConstantExpression lc)
            {
                return (Expression.Constant(ConvertValue(lc.Value, right.Type), right.Type), right);
            }

            // Lift non-nullable T to Nullable<T> if the other side is Nullable<T>
            if (Nullable.GetUnderlyingType(left.Type) == right.Type)
            {
                return (left, Expression.Convert(right, left.Type));
            }

            if (Nullable.GetUnderlyingType(right.Type) == left.Type)
            {
                return (Expression.Convert(left, right.Type), right);
            }

            // Numeric widening (e.g. int + long, int + double, int + decimal)
            Type promoted = PromoteNumericType(left.Type, right.Type);
            return (ConvertToTargetType(left, promoted), ConvertToTargetType(right, promoted));
        }

        private static Expression ConvertToTargetType(Expression expr, Type targetType)
        {
            if (expr.Type == targetType)
            {
                return expr;
            }

            if (expr is ConstantExpression c)
            {
                return Expression.Constant(ConvertValue(c.Value, targetType), targetType);
            }

            return Expression.Convert(expr, targetType);
        }

        private static object? ConvertValue(object? value, Type targetType)
        {
            if (value is null)
            {
                return null;
            }

            Type nonNullTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (value.GetType() == nonNullTarget)
            {
                return value;
            }

            return Convert.ChangeType(value, nonNullTarget, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static object? ExtractConstantObject(CelConstant c) => c.Kind switch
        {
            ConstantKind.Null => null,
            ConstantKind.Bool => c.BoolValue,
            ConstantKind.Int => c.IntValue,
            ConstantKind.Uint => c.UintValue,
            ConstantKind.Double => c.DoubleValue,
            ConstantKind.String => c.StringValue,
            _ => throw new CelQueryTranslationException($"Unsupported constant kind '{c.Kind}'."),
        };

        private static Type PromoteNumericType(Type a, Type b)
        {
            bool isNullable = Nullable.GetUnderlyingType(a) is not null || Nullable.GetUnderlyingType(b) is not null;
            Type ua = Nullable.GetUnderlyingType(a) ?? a;
            Type ub = Nullable.GetUnderlyingType(b) ?? b;

            Type core = (ua == typeof(decimal) || ub == typeof(decimal)) ? typeof(decimal)
                : (ua == typeof(double) || ub == typeof(double)) ? typeof(double)
                : (ua == typeof(float) || ub == typeof(float)) ? typeof(float)
                : (ua == typeof(long) || ub == typeof(long)) ? typeof(long)
                : typeof(int);

            return isNullable ? typeof(Nullable<>).MakeGenericType(core) : core;
        }

        private static TypeMetadata GetTypeMetadata(Type type)
            => s_typeCache.GetOrAdd(type, static t => BuildTypeMetadata(t));

        private static ElementMethods GetElementMethods(Type elementType)
            => s_elementMethodsCache.GetOrAdd(elementType, static t => BuildElementMethods(t));

        private static TypeMetadata BuildTypeMetadata(Type type)
        {
            PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var jsonNamed = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            var clrNamed = new Dictionary<string, PropertyInfo>(props.Length, StringComparer.OrdinalIgnoreCase);
            PropertyInfo? countProp = null;

            foreach (PropertyInfo p in props)
            {
                if (p.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                JsonPropertyNameAttribute? attr = p.GetCustomAttribute<JsonPropertyNameAttribute>();
                if (attr is not null)
                {
                    jsonNamed.TryAdd(attr.Name, p);
                }

                clrNamed.TryAdd(p.Name, p);

                if (countProp is null && string.Equals(p.Name, "Count", StringComparison.Ordinal) && p.PropertyType == typeof(int))
                {
                    countProp = p;
                }
            }

            return new TypeMetadata
            {
                JsonNamedProperties = jsonNamed.ToFrozenDictionary(StringComparer.Ordinal),
                ClrProperties = clrNamed.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                CountProperty = countProp,
                EnumerableElementType = ResolveEnumerableElementType(type),
            };
        }

        private static ElementMethods BuildElementMethods(Type elementType) => new()
        {
            ListType = typeof(List<>).MakeGenericType(elementType),
            ContainsMethod = s_enumerableContains.MakeGenericMethod(elementType),
            AnyMethod = s_enumerableAny2.MakeGenericMethod(elementType),
            AllMethod = s_enumerableAll.MakeGenericMethod(elementType),
            CountMethod = s_enumerableCount.MakeGenericMethod(elementType),
        };

        private static Type? ResolveEnumerableElementType(Type type)
        {
            if (type == typeof(string))
            {
                return null;
            }

            if (type.IsArray)
            {
                return type.GetElementType();
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return type.GetGenericArguments()[0];
            }

            foreach (Type iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    return iface.GetGenericArguments()[0];
                }
            }

            return null;
        }
    }

    private sealed class TypeMetadata
    {
        public required FrozenDictionary<string, PropertyInfo> JsonNamedProperties { get; init; }
        public required FrozenDictionary<string, PropertyInfo> ClrProperties { get; init; }
        public required PropertyInfo? CountProperty { get; init; }
        public required Type? EnumerableElementType { get; init; }

        public PropertyInfo? TryBindProperty(string name)
        {
            if (JsonNamedProperties.TryGetValue(name, out PropertyInfo? prop))
            {
                return prop;
            }

            return ClrProperties.GetValueOrDefault(name);
        }
    }

    private sealed class ElementMethods
    {
        public required Type ListType { get; init; }
        public required MethodInfo ContainsMethod { get; init; }
        public required MethodInfo AnyMethod { get; init; }
        public required MethodInfo AllMethod { get; init; }
        public required MethodInfo CountMethod { get; init; }
    }
}
