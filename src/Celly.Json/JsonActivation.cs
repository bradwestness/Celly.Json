using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// A zero-dictionary-allocation <see cref="IActivation"/> backed directly by a <see cref="JsonElement"/>
/// of kind <see cref="JsonValueKind.Object"/>. Top-level JSON properties are exposed as CEL root variables,
/// with a small inline cache to avoid repeated lookups/wrapper allocations when an expression references
/// the same root variable multiple times.
/// </summary>
/// <remarks>
/// For ultra-low-allocation hot loops, reuse a single instance on the same thread and call
/// <see cref="Reset(JsonElement)"/> before each evaluation.
/// </remarks>
public sealed class JsonElementActivation : IActivation
{
    private JsonElement _root;
    private readonly CelJsonOptions _options;
    private readonly IActivation? _fallback;

    // Inline 4-slot cache (zero heap array allocation) for repeated root variable lookups
    private string? _k0, _k1, _k2, _k3;
    private CelValue? _v0, _v1, _v2, _v3;
    private int _cacheCount;

    /// <summary>
    /// Creates an activation exposing top-level properties of <paramref name="root"/> as CEL variables.
    /// </summary>
    /// <param name="root">A <see cref="JsonElement"/> with <see cref="JsonValueKind.Object"/>.</param>
    /// <param name="options">Optional JSON conversion options.</param>
    /// <param name="fallback">Optional fallback activation consulted when a variable is not found in the JSON root.</param>
    public JsonElementActivation(JsonElement root, CelJsonOptions? options = null, IActivation? fallback = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Expected JsonValueKind.Object, got {root.ValueKind}.", nameof(root));
        }

        _root = root;
        _options = options ?? CelJsonOptions.Default;
        _fallback = fallback;
    }

    /// <summary>
    /// Rebinds this activation to a new <see cref="JsonElement"/> object so it can be reused
    /// across evaluations without allocating a new activation instance.
    /// </summary>
    public void Reset(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Expected JsonValueKind.Object, got {root.ValueKind}.", nameof(root));
        }

        _root = root;
        ClearCache();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ClearCache()
    {
        if (_cacheCount > 0)
        {
            _k0 = _k1 = _k2 = _k3 = null;
            _v0 = _v1 = _v2 = _v3 = null;
            _cacheCount = 0;
        }
    }

    /// <inheritdoc />
    public bool TryFind(string name, out CelValue value)
    {
        int count = _cacheCount;
        if (count > 0)
        {
            if (_v0 is not null && (ReferenceEquals(_k0, name) || string.Equals(_k0, name, StringComparison.Ordinal)))
            {
                value = _v0;
                return true;
            }

            if (count > 1)
            {
                if (_v1 is not null && (ReferenceEquals(_k1, name) || string.Equals(_k1, name, StringComparison.Ordinal)))
                {
                    value = _v1;
                    return true;
                }

                if (count > 2)
                {
                    if (_v2 is not null && (ReferenceEquals(_k2, name) || string.Equals(_k2, name, StringComparison.Ordinal)))
                    {
                        value = _v2;
                        return true;
                    }

                    if (count > 3 && _v3 is not null && (ReferenceEquals(_k3, name) || string.Equals(_k3, name, StringComparison.Ordinal)))
                    {
                        value = _v3;
                        return true;
                    }
                }
            }
        }

        if (JsonElementConverter.TryGetProperty(in _root, name, _options.PropertyNameComparison, out JsonElement prop))
        {
            value = JsonElementConverter.ToFieldCelValue(name, in prop, _options);
            Cache(name, value);
            return true;
        }

        if (_fallback is not null)
        {
            return _fallback.TryFind(name, out value);
        }

        value = NullValue.Instance;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Cache(string name, CelValue value)
    {
        switch (_cacheCount)
        {
            case 0:
                _k0 = name;
                _v0 = value;
                _cacheCount = 1;
                break;
            case 1:
                _k1 = name;
                _v1 = value;
                _cacheCount = 2;
                break;
            case 2:
                _k2 = name;
                _v2 = value;
                _cacheCount = 3;
                break;
            case 3:
                _k3 = name;
                _v3 = value;
                _cacheCount = 4;
                break;
        }
    }
}

/// <summary>
/// A zero-dictionary-allocation <see cref="IActivation"/> backed directly by a <see cref="JsonObject"/>.
/// Top-level JSON properties are exposed as CEL root variables with an inline lookup cache.
/// </summary>
public sealed class JsonNodeActivation : IActivation
{
    private JsonObject _root;
    private readonly CelJsonOptions _options;
    private readonly IActivation? _fallback;

    private string? _k0, _k1, _k2, _k3;
    private CelValue? _v0, _v1, _v2, _v3;
    private int _cacheCount;

    /// <summary>
    /// Creates an activation exposing top-level properties of <paramref name="root"/> as CEL variables.
    /// </summary>
    public JsonNodeActivation(JsonObject root, CelJsonOptions? options = null, IActivation? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        _options = options ?? CelJsonOptions.Default;
        _fallback = fallback;
    }

    /// <summary>
    /// Rebinds this activation to a new <see cref="JsonObject"/> for zero-allocation reuse.
    /// </summary>
    public void Reset(JsonObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        if (_cacheCount > 0)
        {
            _k0 = _k1 = _k2 = _k3 = null;
            _v0 = _v1 = _v2 = _v3 = null;
            _cacheCount = 0;
        }
    }

    /// <inheritdoc />
    public bool TryFind(string name, out CelValue value)
    {
        int count = _cacheCount;
        if (count > 0)
        {
            if (_v0 is not null && (ReferenceEquals(_k0, name) || string.Equals(_k0, name, StringComparison.Ordinal)))
            {
                value = _v0;
                return true;
            }

            if (count > 1)
            {
                if (_v1 is not null && (ReferenceEquals(_k1, name) || string.Equals(_k1, name, StringComparison.Ordinal)))
                {
                    value = _v1;
                    return true;
                }

                if (count > 2)
                {
                    if (_v2 is not null && (ReferenceEquals(_k2, name) || string.Equals(_k2, name, StringComparison.Ordinal)))
                    {
                        value = _v2;
                        return true;
                    }

                    if (count > 3 && _v3 is not null && (ReferenceEquals(_k3, name) || string.Equals(_k3, name, StringComparison.Ordinal)))
                    {
                        value = _v3;
                        return true;
                    }
                }
            }
        }

        if (JsonNodeConverter.TryGetProperty(_root, name, _options.PropertyNameComparison, out JsonNode? prop))
        {
            value = JsonNodeConverter.ToCelValue(prop, _options);
            Cache(name, value);
            return true;
        }

        if (_fallback is not null)
        {
            return _fallback.TryFind(name, out value);
        }

        value = NullValue.Instance;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Cache(string name, CelValue value)
    {
        switch (_cacheCount)
        {
            case 0:
                _k0 = name;
                _v0 = value;
                _cacheCount = 1;
                break;
            case 1:
                _k1 = name;
                _v1 = value;
                _cacheCount = 2;
                break;
            case 2:
                _k2 = name;
                _v2 = value;
                _cacheCount = 3;
                break;
            case 3:
                _k3 = name;
                _v3 = value;
                _cacheCount = 4;
                break;
        }
    }
}

/// <summary>
/// A minimal-allocation <see cref="IActivation"/> that binds a single <see cref="JsonElement"/>
/// (of any <see cref="JsonValueKind"/>) to a named CEL variable (e.g., <c>doc</c> or <c>payload</c>).
/// </summary>
public sealed class JsonVariableActivation : IActivation
{
    private readonly string _variableName;
    private readonly CelJsonOptions _options;
    private readonly IActivation? _fallback;
    private JsonElement _element;
    private CelValue? _cached;

    /// <summary>
    /// Creates an activation binding <paramref name="element"/> to <paramref name="variableName"/>.
    /// </summary>
    public JsonVariableActivation(string variableName, JsonElement element, CelJsonOptions? options = null, IActivation? fallback = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(variableName);
        _variableName = variableName;
        _element = element;
        _options = options ?? CelJsonOptions.Default;
        _fallback = fallback;
    }

    /// <summary>
    /// Rebinds the variable to a new <see cref="JsonElement"/> for reuse across evaluations.
    /// </summary>
    public void Reset(JsonElement element)
    {
        _element = element;
        _cached = null;
    }

    /// <inheritdoc />
    public bool TryFind(string name, out CelValue value)
    {
        if (string.Equals(name, _variableName, StringComparison.Ordinal))
        {
            value = _cached ??= JsonElementConverter.ToCelValue(in _element, _options);
            return true;
        }

        if (_fallback is not null)
        {
            return _fallback.TryFind(name, out value);
        }

        value = NullValue.Instance;
        return false;
    }
}
