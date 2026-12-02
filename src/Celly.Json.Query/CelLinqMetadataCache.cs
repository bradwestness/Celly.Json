using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Celly.Json.Query;

/// <summary>
/// Process-wide reflection metadata cache for <see cref="CelLinqExpressionTranslator"/>.
/// </summary>
[RequiresUnreferencedCode(CelLinqExpressionTranslator.AotMessage)]
[RequiresDynamicCode(CelLinqExpressionTranslator.AotMessage)]
internal static class CelLinqMetadataCache
{
    public static readonly PropertyInfo StringLength = typeof(string).GetProperty(nameof(string.Length))
        ?? throw new InvalidOperationException("Could not resolve string.Length.");
    public static readonly MethodInfo StringStartsWith = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])
        ?? throw new InvalidOperationException("Could not resolve string.StartsWith(string).");
    public static readonly MethodInfo StringEndsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string)])
        ?? throw new InvalidOperationException("Could not resolve string.EndsWith(string).");
    public static readonly MethodInfo StringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])
        ?? throw new InvalidOperationException("Could not resolve string.Contains(string).");
    public static readonly MethodInfo StringToLower = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)
        ?? throw new InvalidOperationException("Could not resolve string.ToLower().");
    public static readonly MethodInfo RegexIsMatch = typeof(Regex).GetMethod(nameof(Regex.IsMatch), [typeof(string), typeof(string)])
        ?? throw new InvalidOperationException("Could not resolve Regex.IsMatch(string, string).");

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

    private static readonly MethodInfo s_orderBy = typeof(Queryable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Queryable.OrderBy) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_orderByDescending = typeof(Queryable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Queryable.OrderByDescending) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_thenBy = typeof(Queryable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Queryable.ThenBy) && m.GetParameters().Length == 2);

    private static readonly MethodInfo s_thenByDescending = typeof(Queryable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(m => m.Name == nameof(Queryable.ThenByDescending) && m.GetParameters().Length == 2);

    private readonly record struct OrderByKey(Type SourceType, Type KeyType);

    private static readonly ConcurrentDictionary<Type, TypeMetadata> s_typeCache = new();
    private static readonly ConcurrentDictionary<Type, ElementMethods> s_elementMethodsCache = new();
    private static readonly ConcurrentDictionary<OrderByKey, OrderByMethods> s_orderByMethodsCache = new();

    public static TypeMetadata GetTypeMetadata(Type type)
        => s_typeCache.GetOrAdd(type, static t => BuildTypeMetadata(t));

    public static ElementMethods GetElementMethods(Type elementType)
        => s_elementMethodsCache.GetOrAdd(elementType, static t => BuildElementMethods(t));

    public static OrderByMethods GetOrderByMethods(Type sourceType, Type keyType)
        => s_orderByMethodsCache.GetOrAdd(new OrderByKey(sourceType, keyType), static key => new OrderByMethods
        {
            OrderBy = s_orderBy.MakeGenericMethod(key.SourceType, key.KeyType),
            OrderByDescending = s_orderByDescending.MakeGenericMethod(key.SourceType, key.KeyType),
            ThenBy = s_thenBy.MakeGenericMethod(key.SourceType, key.KeyType),
            ThenByDescending = s_thenByDescending.MakeGenericMethod(key.SourceType, key.KeyType),
        });

    private static TypeMetadata BuildTypeMetadata(Type type)
    {
        PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var celNamed = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        var jsonNamed = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        var clrNamed = new Dictionary<string, PropertyInfo>(props.Length, StringComparer.OrdinalIgnoreCase);
        PropertyInfo? countProp = null;

        foreach (PropertyInfo p in props)
        {
            if (p.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (countProp is null && string.Equals(p.Name, "Count", StringComparison.Ordinal) && p.PropertyType == typeof(int))
            {
                countProp = p;
            }

            if (p.IsDefined(typeof(CelIgnoreAttribute), inherit: true))
            {
                continue;
            }

            CelPropertyNameAttribute? celAttr = p.GetCustomAttribute<CelPropertyNameAttribute>(inherit: true);
            if (celAttr is not null)
            {
                celNamed.TryAdd(celAttr.Name, p);
            }

            JsonPropertyNameAttribute? jsonAttr = p.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true);
            if (jsonAttr is not null)
            {
                jsonNamed.TryAdd(jsonAttr.Name, p);
            }

            clrNamed.TryAdd(p.Name, p);
        }

        return new TypeMetadata
        {
            CelNamedProperties = celNamed.ToFrozenDictionary(StringComparer.Ordinal),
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

    internal sealed class TypeMetadata
    {
        public required FrozenDictionary<string, PropertyInfo> CelNamedProperties { get; init; }
        public required FrozenDictionary<string, PropertyInfo> JsonNamedProperties { get; init; }
        public required FrozenDictionary<string, PropertyInfo> ClrProperties { get; init; }
        public required PropertyInfo? CountProperty { get; init; }
        public required Type? EnumerableElementType { get; init; }

        public PropertyInfo? TryBindProperty(string name)
        {
            if (CelNamedProperties.TryGetValue(name, out PropertyInfo? celProp))
            {
                return celProp;
            }

            if (JsonNamedProperties.TryGetValue(name, out PropertyInfo? jsonProp))
            {
                return jsonProp;
            }

            return ClrProperties.GetValueOrDefault(name);
        }
    }

    internal sealed class ElementMethods
    {
        public required Type ListType { get; init; }
        public required MethodInfo ContainsMethod { get; init; }
        public required MethodInfo AnyMethod { get; init; }
        public required MethodInfo AllMethod { get; init; }
        public required MethodInfo CountMethod { get; init; }
    }

    internal sealed class OrderByMethods
    {
        public required MethodInfo OrderBy { get; init; }
        public required MethodInfo OrderByDescending { get; init; }
        public required MethodInfo ThenBy { get; init; }
        public required MethodInfo ThenByDescending { get; init; }
    }
}
