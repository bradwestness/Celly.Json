using Celly.Checking;
using Celly.Types;

namespace Celly.Json;

/// <summary>
/// An <see cref="ICostEstimator"/> derived from JSON Schema size bounds
/// (<c>maxLength</c>/<c>minLength</c>, <c>maxItems</c>/<c>minItems</c>, <c>maxProperties</c>/<c>minProperties</c>),
/// allowing <see cref="CelEnv.EstimateCost"/> to compute bounded static cost estimates before executing expressions.
/// </summary>
public sealed class JsonSchemaCostEstimator : ICostEstimator
{
    private readonly Dictionary<string, SizeEstimate> _sizes;
    private readonly Dictionary<CelTypeKind, SizeEstimate> _fallbackItemSizes;
    private readonly string? _rootPrefix;

    internal JsonSchemaCostEstimator(
        Dictionary<string, SizeEstimate> sizes,
        Dictionary<CelTypeKind, SizeEstimate> fallbackItemSizes,
        string? rootPrefix = null)
    {
        _sizes = sizes;
        _fallbackItemSizes = fallbackItemSizes;
        _rootPrefix = string.IsNullOrEmpty(rootPrefix) ? null : rootPrefix;
    }

    /// <summary>
    /// Returns a view of this estimator scoped under a single root variable name (e.g., <c>"order"</c>)
    /// to match <see cref="JsonSchemaEnv.CreateForVariable(string, string, CelJsonOptions?, JsonSchemaOptions?, IReadOnlyList{CelLibrary}?, bool, Celly.Providers.ITypeProvider?)"/>.
    /// </summary>
    public JsonSchemaCostEstimator ForVariable(string variableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        return new JsonSchemaCostEstimator(_sizes, _fallbackItemSizes, variableName);
    }

    /// <inheritdoc />
    public SizeEstimate? EstimateSize(string? path, CelType type)
    {
        if (!string.IsNullOrEmpty(path))
        {
            if (_rootPrefix is not null)
            {
                if (string.Equals(path, _rootPrefix, StringComparison.Ordinal))
                {
                    if (_sizes.TryGetValue(string.Empty, out SizeEstimate rootSize))
                    {
                        return rootSize;
                    }
                }
                else if (path.StartsWith(_rootPrefix, StringComparison.Ordinal) &&
                         path.Length > _rootPrefix.Length &&
                         path[_rootPrefix.Length] == '.')
                {
                    string stripped = path[(_rootPrefix.Length + 1)..];
                    if (_sizes.TryGetValue(stripped, out SizeEstimate prefixedSize))
                    {
                        return prefixedSize;
                    }
                }
            }
            else if (_sizes.TryGetValue(path, out SizeEstimate size))
            {
                return size;
            }
        }

        // Comprehension iterator variables (e.g., "r" in roles.exists(r, ...)) are passed with their
        // local identifier name; fall back to the tightest upper bound recorded for array items of that kind.
        if (_fallbackItemSizes.TryGetValue(type.Kind, out SizeEstimate fallback))
        {
            return fallback;
        }

        return null;
    }
}
