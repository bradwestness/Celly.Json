using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace Celly.Json.Query;

internal interface ICelLinqFieldResolver
{
    bool AllowUnmapped { get; }
    bool TryResolve(string celPath, ParameterExpression rootParam, [NotNullWhen(true)] out Expression? expression);
}

/// <summary>
/// Strongly-typed mapper that binds public CEL field paths (such as <c>"customerName"</c> or <c>"itemCount"</c>)
/// to CLR member or computed <see cref="Expression{TDelegate}"/> selectors on <typeparamref name="T"/>
/// for <see cref="CelLinqExpressionTranslator"/>.
/// </summary>
public sealed class CelLinqMapping<T> : ICelLinqFieldResolver
{
    private readonly Dictionary<string, (ParameterExpression Param, Expression Body)> _mappings = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates a new <see cref="CelLinqMapping{T}"/>.
    /// </summary>
    /// <param name="allowUnmapped">
    /// When <see langword="true"/> (default), CEL field paths not explicitly registered fall back
    /// to standard CLR / <c>[JsonPropertyName]</c> property binding.
    /// When <see langword="false"/>, referencing an unmapped field throws <see cref="CelQueryTranslationException"/>.
    /// </param>
    public CelLinqMapping(bool allowUnmapped = true)
    {
        AllowUnmapped = allowUnmapped;
    }

    /// <summary>
    /// Gets whether CEL field paths not explicitly registered in this mapper may fall back
    /// to standard CLR / <c>[JsonPropertyName]</c> property binding.
    /// </summary>
    public bool AllowUnmapped { get; private set; }

    /// <summary>
    /// Configures whether unmapped CEL field paths may fall back to standard CLR property binding.
    /// Set to <see langword="false"/> to enforce a strict allowlist of mapped fields.
    /// </summary>
    public CelLinqMapping<T> AllowUnmappedProperties(bool allow = true)
    {
        AllowUnmapped = allow;
        return this;
    }

    /// <summary>
    /// Maps a CEL field path (top-level like <c>"customerName"</c> or dotted like <c>"customer.name"</c>)
    /// to a strongly-typed selector expression on <typeparamref name="T"/> (including nested navigation
    /// properties or computed expressions such as <c>o =&gt; o.Items.Count</c>).
    /// </summary>
    public CelLinqMapping<T> Map<TProperty>(string celPath, Expression<Func<T, TProperty>> selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(celPath);
        ArgumentNullException.ThrowIfNull(selector);

        _mappings[celPath] = (selector.Parameters[0], selector.Body);
        return this;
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
