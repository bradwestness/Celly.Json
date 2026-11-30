using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace Celly.Json.Query;

internal interface ICelLinqFieldResolver
{
    bool AllowUnmapped { get; }
    bool TryResolve(string celPath, ParameterExpression rootParam, [NotNullWhen(true)] out Expression? expression);
}

/// <summary>
/// Immutable, strongly-typed mapper that binds public CEL field paths (such as <c>"customerName"</c> or <c>"itemCount"</c>)
/// to CLR member or computed <see cref="Expression{TDelegate}"/> selectors on <typeparamref name="T"/>
/// for <see cref="CelLinqExpressionTranslator"/>.
/// </summary>
public sealed class CelLinqMapping<T> : ICelLinqFieldResolver
{
    private readonly FrozenDictionary<string, (ParameterExpression Param, Expression Body)> _mappings;

    /// <summary>
    /// Creates an empty immutable <see cref="CelLinqMapping{T}"/>.
    /// </summary>
    /// <param name="allowUnmapped">
    /// When <see langword="true"/> (default), CEL field paths not explicitly registered fall back
    /// to standard CLR / <c>[JsonPropertyName]</c> property binding.
    /// When <see langword="false"/>, referencing an unmapped field throws <see cref="CelQueryTranslationException"/>.
    /// </param>
    public CelLinqMapping(bool allowUnmapped = true)
        : this(FrozenDictionary<string, (ParameterExpression Param, Expression Body)>.Empty, allowUnmapped)
    {
    }

    private CelLinqMapping(
        FrozenDictionary<string, (ParameterExpression Param, Expression Body)> mappings,
        bool allowUnmapped)
    {
        _mappings = mappings;
        AllowUnmapped = allowUnmapped;
    }

    /// <summary>
    /// Gets whether CEL field paths not explicitly registered in this mapper may fall back
    /// to standard CLR property binding.
    /// </summary>
    public bool AllowUnmapped { get; }

    /// <summary>
    /// Returns a new <see cref="CelLinqMapping{T}"/> with <see cref="AllowUnmapped"/> set to <paramref name="allow"/>.
    /// Set to <see langword="false"/> to enforce a strict allowlist of mapped fields.
    /// </summary>
    public CelLinqMapping<T> AllowUnmappedProperties(bool allow = true)
        => allow == AllowUnmapped ? this : new CelLinqMapping<T>(_mappings, allow);

    /// <summary>
    /// Returns a new <see cref="CelLinqMapping{T}"/> with a CEL field path (top-level like <c>"customerName"</c>
    /// or dotted like <c>"customer.name"</c>) mapped to a strongly-typed selector expression on <typeparamref name="T"/>
    /// (including nested navigation properties or computed expressions such as <c>o =&gt; o.Items.Count</c>).
    /// </summary>
    public CelLinqMapping<T> Map<TProperty>(string celPath, Expression<Func<T, TProperty>> selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(celPath);
        ArgumentNullException.ThrowIfNull(selector);

        var next = new Dictionary<string, (ParameterExpression Param, Expression Body)>(_mappings.Count + 1, StringComparer.Ordinal);
        foreach (KeyValuePair<string, (ParameterExpression Param, Expression Body)> kvp in _mappings)
        {
            next[kvp.Key] = kvp.Value;
        }

        next[celPath] = (selector.Parameters[0], selector.Body);
        return new CelLinqMapping<T>(next.ToFrozenDictionary(StringComparer.Ordinal), AllowUnmapped);
    }

    bool ICelLinqFieldResolver.TryResolve(string celPath, ParameterExpression rootParam, [NotNullWhen(true)] out Expression? expression)
    {
        if (_mappings.TryGetValue(celPath, out (ParameterExpression Param, Expression Body) entry))
        {
            expression = new ParameterReplacer(entry.Param, rootParam).Visit(entry.Body);
            return true;
        }

        expression = null;
        return false;
    }

    private sealed class ParameterReplacer(ParameterExpression source, ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == source ? target : base.VisitParameter(node);
    }
}
