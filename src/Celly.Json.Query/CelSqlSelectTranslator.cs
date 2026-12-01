using System.Text;
using Celly.Ast;
using Celly.Parsing;
using Celly.Types;

namespace Celly.Json.Query;

/// <summary>
/// Translates Google AIP-157 style field-mask strings (e.g., <c>"id, user.name, user.age as age"</c>)
/// into dialect-specific SQL <c>SELECT</c> projection lists, enforcing <see cref="CelQueryPolicy"/>
/// and applying <see cref="CelFieldMapping"/>.
/// </summary>
internal static class CelSqlSelectTranslator
{
    internal static string TranslateCore(
        string fieldMask,
        ICelQueryDialect dialect,
        CelEnv? env,
        string rootSource,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldMask);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);

        List<(string PathExpr, string? ExplicitAlias)> items = ParseFieldMask(fieldMask);
        CelEnv effectiveEnv = env ?? CelEnv.Default;
        var sb = new StringBuilder();

        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            (string pathExpr, string? explicitAlias) = items[i];
            (List<string> rawSegments, CelQueryValueKind kind) = ParseAndValidateField(
                pathExpr,
                effectiveEnv,
                env,
                stripRootVariable,
                policy);

            IReadOnlyList<string> mappedSegments = mapping is not null ? mapping.Resolve(rawSegments) : rawSegments;
            string sqlExpr = dialect.FormatFieldAccess(rootSource, mappedSegments, kind);
            string alias = explicitAlias ?? string.Join('_', rawSegments);
            sb.Append(sqlExpr).Append(" AS ").Append(dialect.FormatSelectAlias(alias));
        }

        return sb.ToString();
    }

    private static (List<string> Segments, CelQueryValueKind Kind) ParseAndValidateField(
        string pathExpr,
        CelEnv effectiveEnv,
        CelEnv? schemaEnv,
        string? stripRootVariable,
        CelQueryPolicy? policy)
    {
        ParseResult parsed = effectiveEnv.Parse(pathExpr);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new CelQueryTranslationException($"CEL parse error in select field '{pathExpr}': {string.Join("; ", parsed.Issues)}");
        }

        if (schemaEnv is not null && schemaEnv.Settings.Declarations.Count > 0)
        {
            var check = schemaEnv.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new CelQueryTranslationException($"CEL type check error in select field '{pathExpr}': {string.Join("; ", check.Issues)}");
            }
        }

        policy?.Validate(parsed.Ast, stripRootVariable);

        var segments = new List<string>();
        if (!CollectFieldSegments(parsed.Ast.Expr, stripRootVariable, segments) || segments.Count == 0)
        {
            throw new CelQueryTranslationException($"Select field '{pathExpr}' must be a JSON field path.");
        }

        CelQueryValueKind kind = ResolveAstKind(parsed.Ast, parsed.Ast.Expr);
        return (segments, kind);
    }

    private static bool CollectFieldSegments(Expr expr, string? stripRootVariable, List<string> segments)
    {
        switch (expr)
        {
            case IdentExpr id:
                if (stripRootVariable is not null && string.Equals(id.Name, stripRootVariable, StringComparison.Ordinal))
                {
                    return true;
                }

                segments.Add(id.Name);
                return true;

            case SelectExpr { TestOnly: false } sel:
                if (!CollectFieldSegments(sel.Operand, stripRootVariable, segments))
                {
                    return false;
                }

                segments.Add(sel.Field);
                return true;

            case CallExpr { Function: "_[_]", Args.Count: 2 } idx when idx.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } key:
                if (!CollectFieldSegments(idx.Args[0], stripRootVariable, segments))
                {
                    return false;
                }

                segments.Add(key.Value.StringValue);
                return true;

            default:
                return false;
        }
    }

    private static CelQueryValueKind ResolveAstKind(CelAbstractSyntax ast, Expr expr)
    {
        if (ast.TypeMap is not null && ast.TypeMap.TryGetValue(expr.Id, out CelType? celType))
        {
            return celType.Kind switch
            {
                CelTypeKind.Bool => CelQueryValueKind.Boolean,
                CelTypeKind.Int or CelTypeKind.Uint => CelQueryValueKind.Integer,
                CelTypeKind.Double => CelQueryValueKind.Number,
                CelTypeKind.String => CelQueryValueKind.Text,
                CelTypeKind.List => CelQueryValueKind.Array,
                CelTypeKind.Map or CelTypeKind.Struct => CelQueryValueKind.Map,
                _ => CelQueryValueKind.Unknown,
            };
        }

        return CelQueryValueKind.Unknown;
    }

    private static List<(string PathExpr, string? ExplicitAlias)> ParseFieldMask(string fieldMask)
    {
        string[] parts = fieldMask.Split(',');
        var result = new List<(string, string?)>(parts.Length);

        foreach (string part in parts)
        {
            ReadOnlySpan<char> trimmed = part.Trim();
            if (trimmed.IsEmpty)
            {
                throw new CelQueryTranslationException("Select field mask contains an empty field.");
            }

            (string pathExpr, string? alias) = SplitAlias(trimmed);
            result.Add((pathExpr, alias));
        }

        return result;
    }

    private static (string PathExpr, string? Alias) SplitAlias(ReadOnlySpan<char> entry)
    {
        int asIndex = entry.LastIndexOf(" as ", StringComparison.OrdinalIgnoreCase);
        if (asIndex <= 0)
        {
            return (entry.ToString(), null);
        }

        ReadOnlySpan<char> path = entry[..asIndex].TrimEnd();
        ReadOnlySpan<char> alias = entry[(asIndex + 4)..].TrimStart();
        if (path.IsEmpty || alias.IsEmpty)
        {
            throw new CelQueryTranslationException($"Invalid select field alias syntax: '{entry.ToString()}'.");
        }

        return (path.ToString(), alias.ToString());
    }
}
