namespace Celly.Json.Query;

/// <summary>
/// Specifies the CEL field name used when binding a CLR property in <see cref="CelLinqExpressionTranslator"/>,
/// taking precedence over <see cref="System.Text.Json.Serialization.JsonPropertyNameAttribute"/> and the CLR property name
/// without affecting JSON serialization.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class CelPropertyNameAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of <see cref="CelPropertyNameAttribute"/> with the specified CEL field name.
    /// </summary>
    public CelPropertyNameAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>
    /// Gets the CEL field name for this property.
    /// </summary>
    public string Name { get; }
}

/// <summary>
/// Excludes a CLR property from automatic reflection-based binding in <see cref="CelLinqExpressionTranslator"/>,
/// preventing callers from filtering or sorting on sensitive or internal properties without affecting JSON serialization.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class CelIgnoreAttribute : Attribute
{
}
