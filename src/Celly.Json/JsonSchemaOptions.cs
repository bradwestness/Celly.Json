namespace Celly.Json;

/// <summary>
/// Configuration options for translating a JSON Schema into Celly static type declarations.
/// </summary>
public sealed class JsonSchemaOptions
{
    /// <summary>
    /// Default options: strict property checking on schema objects that define <c>properties</c>,
    /// and JSON Schema <c>format</c> keywords left as strings.
    /// </summary>
    public static JsonSchemaOptions Default { get; } = new();

    /// <summary>
    /// Controls how <c>additionalProperties</c> affects unknown field lookups on objects that define
    /// <c>properties</c>. When <see langword="true"/> (default), referencing an undeclared field on an object
    /// with <c>properties</c> fails static type checking unless <c>additionalProperties</c> is explicitly
    /// set to <see langword="true"/> or a subschema. When <see langword="false"/>, undeclared fields resolve
    /// to <c>dyn</c> unless <c>additionalProperties</c> is explicitly <see langword="false"/>.
    /// </summary>
    public bool StrictObjectProperties { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/>, maps JSON Schema string <c>format</c> keywords to native CEL types:
    /// <c>date-time</c> → <c>google.protobuf.Timestamp</c>,
    /// <c>duration</c> → <c>google.protobuf.Duration</c>,
    /// and <c>byte</c> → <c>bytes</c> (base64).
    /// Pair with <see cref="JsonSchemaTypeProvider.CreateJsonOptions"/> so runtime evaluation parses
    /// those fields into the matching CEL types automatically.
    /// </summary>
    public bool MapFormats { get; init; }
}
