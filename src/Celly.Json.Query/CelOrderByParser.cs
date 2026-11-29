namespace Celly.Json.Query;

internal readonly record struct CelOrderByClause(string Expression, bool Descending);

internal static class CelOrderByParser
{
    public static List<CelOrderByClause> Parse(string orderBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderBy);

        var clauses = new List<CelOrderByClause>();
        int start = 0;
        int parenDepth = 0;
        int bracketDepth = 0;
        int braceDepth = 0;
        char quote = '\0';

        for (int i = 0; i < orderBy.Length; i++)
        {
            char ch = orderBy[i];
            if (quote != '\0')
            {
                if (ch == '\\' && i + 1 < orderBy.Length)
                {
                    i++;
                }
                else if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            switch (ch)
            {
                case '\'' or '"':
                    quote = ch;
                    break;
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    braceDepth--;
                    break;
                case ',' when parenDepth == 0 && bracketDepth == 0 && braceDepth == 0:
                    clauses.Add(ParseSingleClause(orderBy.AsSpan(start, i - start)));
                    start = i + 1;
                    break;
            }
        }

        clauses.Add(ParseSingleClause(orderBy.AsSpan(start)));
        return clauses;
    }

    private static CelOrderByClause ParseSingleClause(ReadOnlySpan<char> raw)
    {
        ReadOnlySpan<char> trimmed = raw.Trim();
        if (trimmed.IsEmpty)
        {
            throw new CelQueryTranslationException("Order-by expression contains an empty clause.");
        }

        int lastSpace = -1;
        for (int i = trimmed.Length - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                lastSpace = i;
                break;
            }
        }

        if (lastSpace > 0)
        {
            ReadOnlySpan<char> suffix = trimmed[(lastSpace + 1)..];
            if (suffix.Equals("desc", StringComparison.OrdinalIgnoreCase))
            {
                string expr = trimmed[..lastSpace].TrimEnd().ToString();
                return new CelOrderByClause(expr, Descending: true);
            }

            if (suffix.Equals("asc", StringComparison.OrdinalIgnoreCase))
            {
                string expr = trimmed[..lastSpace].TrimEnd().ToString();
                return new CelOrderByClause(expr, Descending: false);
            }
        }

        return new CelOrderByClause(trimmed.ToString(), Descending: false);
    }
}
