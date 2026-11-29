using Celly.Interpreter;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Configuration options for <c>Celly.Json.AspNetCore</c> services, endpoint filters,
/// and authorization handlers.
/// </summary>
public sealed class CellyJsonAspNetCoreOptions
{
    /// <summary>
    /// Default shared immutable-by-convention options instance used when <c>AddCellyJson()</c> is not registered.
    /// </summary>
    internal static CellyJsonAspNetCoreOptions Default { get; } = new();
    /// <summary>
    /// JSON conversion options used when lazily adapting JSON request bodies.
    /// Defaults to <see cref="CelJsonOptions.Default"/>.
    /// </summary>
    public CelJsonOptions JsonOptions { get; set; } = CelJsonOptions.Default;

    /// <summary>
    /// Optional runtime evaluation limits applied to CEL evaluations in filters and authorization handlers.
    /// </summary>
    public EvalLimits? EvalLimits { get; set; }

    /// <summary>
    /// Maximum number of compiled <see cref="CelProgram"/> instances retained in <see cref="ICelProgramCache"/>.
    /// Defaults to <c>1024</c>.
    /// </summary>
    public int MaxCachedPrograms { get; set; } = 1024;

    /// <summary>
    /// Maximum JSON request body size (in bytes) that will be buffered and parsed for CEL expressions
    /// referencing <c>body</c>. Defaults to <c>1 MiB</c>.
    /// </summary>
    public long MaxJsonBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Whether to include <see cref="JsonLibrary.Instance"/> (<c>json.parse</c>, <c>json.stringify</c>)
    /// in the registered <see cref="CelEnv"/>. Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnableJsonLibrary { get; set; } = true;

    /// <summary>
    /// Whether to enable CEL optional syntax (<c>.?field</c>, <c>[?index]</c>) in the registered <see cref="CelEnv"/>.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnableOptionalSyntax { get; set; } = true;

    /// <summary>
    /// Additional <see cref="CelLibrary"/> instances to register in the <see cref="CelEnv"/>.
    /// </summary>
    public IList<CelLibrary> AdditionalLibraries { get; } = [];
}
