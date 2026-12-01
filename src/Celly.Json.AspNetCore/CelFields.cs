using System.Reflection;
using System.Security.Claims;
using Celly.Interpreter;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Minimal API query-string binder for a Google AIP-157 style field mask (<c>?fields=id,user.name,items.price</c>).
/// Pairs with <see cref="CelJsonProjector"/> and <see cref="CelJsonProjectedHttpResult"/> to declaratively
/// trim or redact JSON responses per request or user role.
/// </summary>
public sealed class CelFields : IEndpointParameterMetadataProvider
{
    /// <summary>
    /// Shared empty field mask representing the absence of a <c>?fields=</c> query parameter.
    /// </summary>
    public static CelFields Empty { get; } = new(rawExpression: null, paths: []);

    private CelFields(string? rawExpression, IReadOnlyList<string> paths)
    {
        RawExpression = rawExpression;
        Paths = paths;
    }

    /// <summary>
    /// Gets the raw <c>fields</c> query string, or <see langword="null"/> if not provided.
    /// </summary>
    public string? RawExpression { get; }

    /// <summary>
    /// Gets the validated dotted field paths requested by the client (e.g., <c>"id"</c>, <c>"user.name"</c>).
    /// </summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>
    /// Gets whether at least one field path was requested.
    /// </summary>
    public bool HasValue => Paths.Count > 0;

    /// <summary>
    /// Parses and validates a comma-separated AIP-157 field mask string into a <see cref="CelFields"/> instance.
    /// </summary>
    public static bool TryParse(string? raw, out CelFields fields, out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            fields = Empty;
            error = null;
            return true;
        }

        string[] parts = raw.Split(',');
        var paths = new List<string>(parts.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (!IsValidFieldPath(trimmed))
            {
                fields = Empty;
                error = $"Invalid field mask path '{part.Trim()}'. Expected comma-separated dotted field paths (e.g., 'id,user.name').";
                return false;
            }

            if (seen.Add(trimmed))
            {
                paths.Add(trimmed);
            }
        }

        fields = new CelFields(raw, paths);
        error = null;
        return true;
    }

    /// <summary>
    /// Returns a new <see cref="CelFields"/> containing only paths allowed by <paramref name="allowedPaths"/>
    /// (matching exact paths or descendants of an allowed prefix).
    /// When this instance is empty, returns a <see cref="CelFields"/> restricted to <paramref name="allowedPaths"/>.
    /// </summary>
    public CelFields Intersect(IReadOnlySet<string> allowedPaths)
    {
        ArgumentNullException.ThrowIfNull(allowedPaths);

        if (!HasValue)
        {
            return new CelFields(string.Join(',', allowedPaths), [.. allowedPaths]);
        }

        var filtered = new List<string>(Paths.Count);
        foreach (string path in Paths)
        {
            if (MatchesAnyPathOrPrefix(path, allowedPaths))
            {
                filtered.Add(path);
            }
        }

        return filtered.Count == 0
            ? Empty
            : new CelFields(string.Join(',', filtered), filtered);
    }

    /// <summary>
    /// Returns a new <see cref="CelFields"/> with any path matching <paramref name="deniedPaths"/>
    /// (exact match or descendant of a denied prefix) removed.
    /// </summary>
    public CelFields Except(IReadOnlySet<string> deniedPaths)
    {
        ArgumentNullException.ThrowIfNull(deniedPaths);

        if (!HasValue || deniedPaths.Count == 0)
        {
            return this;
        }

        var filtered = new List<string>(Paths.Count);
        foreach (string path in Paths)
        {
            if (!MatchesAnyPathOrPrefix(path, deniedPaths))
            {
                filtered.Add(path);
            }
        }

        return filtered.Count == 0
            ? Empty
            : new CelFields(string.Join(',', filtered), filtered);
    }

    /// <summary>
    /// Converts this field mask into <see cref="CelJsonProjectionOptions"/> for zero-DOM projection
    /// with <see cref="CelJsonProjector"/> or <see cref="CelJsonProjectedHttpResult"/>.
    /// </summary>
    public CelJsonProjectionOptions ToProjectionOptions(
        IReadOnlySet<string>? redactPaths = null,
        string? redactionReplacement = "[REDACTED]",
        bool omitRedacted = false,
        IReadOnlyDictionary<string, CelProgram>? computedFields = null,
        CelJsonOptions? jsonOptions = null,
        EvalLimits? evalLimits = null)
        => new()
        {
            IncludePaths = HasValue ? Paths : null,
            RedactPaths = redactPaths,
            RedactionReplacement = redactionReplacement,
            OmitRedacted = omitRedacted,
            ComputedFields = computedFields,
            JsonOptions = jsonOptions,
            EvalLimits = evalLimits,
        };

    /// <summary>
    /// Converts this field mask into <see cref="CelJsonProjectionOptions"/>, automatically applying
    /// <paramref name="redactPaths"/> unless <paramref name="user"/> belongs to one of <paramref name="unredactedRoles"/>.
    /// </summary>
    public CelJsonProjectionOptions ToProjectionOptionsForUser(
        ClaimsPrincipal user,
        IReadOnlySet<string> redactPaths,
        IReadOnlyList<string> unredactedRoles,
        string? redactionReplacement = "[REDACTED]",
        bool omitRedacted = false,
        IReadOnlyDictionary<string, CelProgram>? computedFields = null,
        CelJsonOptions? jsonOptions = null,
        EvalLimits? evalLimits = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(redactPaths);
        ArgumentNullException.ThrowIfNull(unredactedRoles);

        bool canViewUnredacted = false;
        for (int i = 0; i < unredactedRoles.Count; i++)
        {
            if (user.IsInRole(unredactedRoles[i]))
            {
                canViewUnredacted = true;
                break;
            }
        }

        return ToProjectionOptions(
            redactPaths: canViewUnredacted ? null : redactPaths,
            redactionReplacement: redactionReplacement,
            omitRedacted: omitRedacted,
            computedFields: computedFields,
            jsonOptions: jsonOptions,
            evalLimits: evalLimits);
    }

    /// <summary>
    /// ASP.NET Core Minimal API parameter binder entry point.
    /// </summary>
    public static ValueTask<CelFields?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parameter);

        string paramName = parameter.Name ?? "fields";
        string? raw = context.Request.Query.TryGetValue(paramName, out var values)
            ? values.ToString()
            : (!string.Equals(paramName, "fields", StringComparison.OrdinalIgnoreCase) &&
               context.Request.Query.TryGetValue("fields", out var fallbackValues)
                ? fallbackValues.ToString()
                : null);

        if (!TryParse(raw, out CelFields fields, out string? error))
        {
            throw new BadHttpRequestException(error ?? "Invalid fields mask.", StatusCodes.Status400BadRequest);
        }

        return ValueTask.FromResult<CelFields?>(fields);
    }

    /// <summary>
    /// Populates OpenAPI / endpoint metadata describing this <see cref="CelFields"/> query parameter.
    /// </summary>
    public static void PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(builder);

        string name = parameter.Name ?? "fields";
        builder.Metadata.Add(new CelQueryParameterMetadata(
            ParameterName: name,
            Kind: "fields",
            SchemaType: "string",
            Description: "Comma-separated Google AIP-157 field mask specifying which JSON fields to include in the response.",
            Example: "id,user.name,items.price",
            Required: false));
    }

    private static bool IsValidFieldPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        int segStart = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '.')
            {
                int segLen = i - segStart;
                if (segLen == 0)
                {
                    return false;
                }

                for (int j = segStart; j < i; j++)
                {
                    char ch = path[j];
                    if (char.IsWhiteSpace(ch) || char.IsControl(ch))
                    {
                        return false;
                    }
                }

                segStart = i + 1;
            }
        }

        return true;
    }

    private static bool MatchesAnyPathOrPrefix(string path, IReadOnlySet<string> set)
    {
        if (set.Contains(path))
        {
            return true;
        }

        int dot = path.IndexOf('.', StringComparison.Ordinal);
        while (dot > 0)
        {
            if (set.Contains(path[..dot]))
            {
                return true;
            }

            dot = path.IndexOf('.', dot + 1);
        }

        return false;
    }
}
