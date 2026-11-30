namespace Celly.Json.Query;

/// <summary>
/// Maps public CEL field paths to underlying JSON document / database field paths
/// for <see cref="CelSqlQueryTranslator"/> and <see cref="MongoFilterTranslator"/>,
/// decoupling API filter contracts from storage schemas and optionally enforcing an allowlist.
/// </summary>
public sealed class CelFieldMapping
{
    private readonly Dictionary<string, string[]> _mappings = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates a new <see cref="CelFieldMapping"/>.
    /// </summary>
    /// <param name="allowUnmapped">
    /// When <see langword="true"/> (default), CEL paths not explicitly mapped pass through unchanged.
    /// When <see langword="false"/>, referencing an unmapped field throws <see cref="CelQueryTranslationException"/>.
    /// </param>
    public CelFieldMapping(bool allowUnmapped = true)
    {
        AllowUnmapped = allowUnmapped;
    }

    /// <summary>
    /// Gets whether unmapped CEL field paths are allowed to pass through unchanged.
    /// </summary>
    public bool AllowUnmapped { get; }

    /// <summary>
    /// Maps a dotted CEL field path (e.g., <c>"customerName"</c> or <c>"customer.name"</c>)
    /// to a dotted target storage path (e.g., <c>"user.full_name"</c>).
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

        _mappings[celFieldPath] = segments;
        return this;
    }

    /// <summary>
    /// Maps a dotted CEL field path to explicit target path segments (useful when a storage field name contains dots).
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

        _mappings[celFieldPath] = copy;
        return this;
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
