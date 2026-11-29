namespace Celly.Json;

/// <summary>
/// Controls how JSON numeric tokens are mapped to CEL numeric types
/// (<see cref="Celly.Values.IntValue"/>, <see cref="Celly.Values.UintValue"/>, or <see cref="Celly.Values.DoubleValue"/>).
/// </summary>
public enum CelJsonNumberHandling
{
    /// <summary>
    /// Maps JSON integer tokens that fit in <see cref="long"/> to CEL <c>int</c>,
    /// and fractional, exponent, or out-of-range numbers to CEL <c>double</c>.
    /// </summary>
    Int64IfWholeElseDouble = 0,

    /// <summary>
    /// Maps JSON integer tokens to CEL <c>int</c> if they fit in <see cref="long"/>,
    /// otherwise CEL <c>uint</c> if they fit in <see cref="ulong"/>, otherwise CEL <c>double</c>.
    /// </summary>
    PreferInt64ThenUInt64ThenDouble = 1,

    /// <summary>
    /// Maps every JSON number to CEL <c>double</c> (matching JavaScript/IEEE-754 JSON semantics).
    /// </summary>
    AlwaysDouble = 2,
}

/// <summary>
/// Well-known JSON Schema string formats that map to native CEL types.
/// </summary>
public enum JsonStringFormat
{
    /// <summary>No special format; remains a CEL <c>string</c>.</summary>
    None = 0,

    /// <summary>RFC 3339 timestamp (<c>"format": "date-time"</c>) → CEL <c>timestamp</c>.</summary>
    DateTime = 1,

    /// <summary>Protobuf/CEL duration (<c>"format": "duration"</c>) → CEL <c>duration</c>.</summary>
    Duration = 2,

    /// <summary>Base64-encoded bytes (<c>"format": "byte"</c>) → CEL <c>bytes</c>.</summary>
    Byte = 3,
}

/// <summary>
/// Configuration options for adapting <see cref="System.Text.Json"/> values into Celly.
/// Instances are immutable and safe to share across threads.
/// </summary>
public sealed class CelJsonOptions
{
    /// <summary>
    /// Default options: <see cref="CelJsonNumberHandling.Int64IfWholeElseDouble"/> and ordinal property lookup.
    /// </summary>
    public static CelJsonOptions Default { get; } = new();

    /// <summary>
    /// Controls how JSON numbers are converted to CEL numeric values.
    /// Defaults to <see cref="CelJsonNumberHandling.Int64IfWholeElseDouble"/>.
    /// </summary>
    public CelJsonNumberHandling NumberHandling { get; init; } = CelJsonNumberHandling.Int64IfWholeElseDouble;

    /// <summary>
    /// Controls property name matching for JSON objects.
    /// Defaults to <see cref="StringComparison.Ordinal"/>, which uses the fastest direct lookup path.
    /// </summary>
    public StringComparison PropertyNameComparison { get; init; } = StringComparison.Ordinal;

    /// <summary>
    /// Optional map of property names to <see cref="JsonStringFormat"/>s (populated automatically
    /// by <see cref="JsonSchemaTypeProvider.CreateJsonOptions"/> when <see cref="JsonSchemaOptions.MapFormats"/> is enabled).
    /// When <see langword="null"/>, string fields are never inspected for format conversion (zero overhead).
    /// </summary>
    public IReadOnlyDictionary<string, JsonStringFormat>? FieldFormats { get; init; }
}
