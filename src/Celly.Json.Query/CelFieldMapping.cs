using System.Collections.Frozen;

namespace Celly.Json.Query;

/// <summary>
/// Immutable mapping from public CEL field paths to underlying JSON document / database field paths
/// for <see cref="CelSqlQueryTranslator"/> and <see cref="MongoFilterTranslator"/>,
/// decoupling API filter contracts from storage schemas and optionally enforcing an allowlist.
/// </summary>
public sealed class CelFieldMapping
{
    private readonly FrozenDictionary<string, string[]> _mappings;

    /// <summary>
    /// Creates an empty immutable <see cref="CelFieldMapping"/>.
    /// </summary>
    /// <param name="allowUnmapped">
    /// When <see langword="true"/> (default), CEL paths not explicitly mapped pass through unchanged.
    /// When <see langword="false"/>, referencing an unmapped field throws <see cref="CelQueryTranslationException"/>.
    /// </param>
    public CelFieldMapping(bool allowUnmapped = true)
        : this(FrozenDictionary<string, string[]>.Empty, allowUnmapped)
    {
    }

    private CelFieldMapping(FrozenDictionary<string, string[]> mappings, bool allowUnmapped)
    {
        _mappings = mappings;
        AllowUnmapped = allowUnmapped;
    }

    /// <summary>
    /// Gets whether unmapped CEL field paths are allowed to pass through unchanged.
    /// </summary>
    public bool AllowUnmapped { get; }

    /// <summary>
    /// Returns a new <see cref="CelFieldMapping"/> with the specified dotted CEL field path
    /// (e.g., <c>"customerName"</c> or <c>"customer.name"</c>) mapped to a dotted target storage path
    /// (e.g., <c>"user.full_name"</c>).
    /// </summary>
    public CelFieldMapping Map(string celFieldPath, string targetFieldPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(celFieldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFieldPath);

        string[] segments = targetFieldPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new ArgumentException("Target field path must contain at least one segment.", nameof(targetFieldPath));
        }

        return WithMapping(celFieldPath, segments);
    }

    /// <summary>
    /// Returns a new <see cref="CelFieldMapping"/> with the specified dotted CEL field path mapped
    /// to explicit target path segments (useful when a storage field name contains dots).
    /// </summary>
    public CelFieldMapping Map(string celFieldPath, IReadOnlyList<string> targetSegments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(celFieldPath);
        ArgumentNullException.ThrowIfNull(targetSegments);

        if (targetSegments.Count == 0)
        {
            throw new ArgumentException("Target segments must contain at least one segment.", nameof(targetSegments));
        }

        string[] copy = new string[targetSegments.Count];
        for (int i = 0; i < targetSegments.Count; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetSegments[i]);
            copy[i] = targetSegments[i];
        }

        return WithMapping(celFieldPath, copy);
    }

    private CelFieldMapping WithMapping(string celFieldPath, string[] targetSegments)
    {
        var next = new Dictionary<string, string[]>(_mappings.Count + 1, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string[]> kvp in _mappings)
        {
            next[kvp.Key] = kvp.Value;
        }

        next[celFieldPath] = targetSegments;
        return new CelFieldMapping(next.ToFrozenDictionary(StringComparer.Ordinal), AllowUnmapped);
    }

    internal IReadOnlyList<string> Resolve(IReadOnlyList<string> celSegments)
    {
        if (celSegments.Count == 0)
        {
            return celSegments;
        }

        string joined = celSegments.Count == 1 ? celSegments[0] : string.Join('.', celSegments);
        if (_mappings.TryGetValue(joined, out string[]? exact))
        {
            return exact;
        }

        // Longest prefix match (e.g., mapping "customer" -> "user" rewrites ["customer", "name"] -> ["user", "name"])
        for (int prefixLen = celSegments.Count - 1; prefixLen >= 1; prefixLen--)
        {
            string prefix = prefixLen == 1
                ? celSegments[0]
                : string.Join('.', celSegments.Take(prefixLen));

            if (_mappings.TryGetValue(prefix, out string[]? mappedPrefix))
            {
                int remaining = celSegments.Count - prefixLen;
                string[] combined = new string[mappedPrefix.Length + remaining];
                Array.Copy(mappedPrefix, combined, mappedPrefix.Length);
                for (int i = 0; i < remaining; i++)
                {
                    combined[mappedPrefix.Length + i] = celSegments[prefixLen + i];
                }

                return combined;
            }
        }

        if (!AllowUnmapped)
        {
            throw new CelQueryTranslationException($"Field '{joined}' is not mapped in {nameof(CelFieldMapping)}.");
        }

        return celSegments;
    }

    internal string ResolveDotPath(string celDotPath)
    {
        if (_mappings.TryGetValue(celDotPath, out string[]? exact))
        {
            return string.Join('.', exact);
        }

        int dot = celDotPath.LastIndexOf('.');
        while (dot > 0)
        {
            string prefix = celDotPath[..dot];
            if (_mappings.TryGetValue(prefix, out string[]? mappedPrefix))
            {
                return string.Join('.', mappedPrefix) + celDotPath[dot..];
            }

            dot = celDotPath.LastIndexOf('.', dot - 1);
        }

        if (!AllowUnmapped)
        {
            throw new CelQueryTranslationException($"Field '{celDotPath}' is not mapped in {nameof(CelFieldMapping)}.");
        }

        return celDotPath;
    }
}
