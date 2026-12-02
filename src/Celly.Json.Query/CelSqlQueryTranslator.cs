using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Celly.Ast;
using Celly.Interpreter;
using Celly.Parsing;
using Celly.Types;

namespace Celly.Json.Query;

/// <summary>
/// Translates CEL expressions (<see cref="CelAbstractSyntax"/>) over JSON documents into parameterized
/// SQL <c>WHERE</c> predicates for any <see cref="ICelQueryDialect"/> (Cosmos DB, PostgreSQL <c>jsonb</c>,
/// SQL Server JSON columns, SQLite JSON, or custom dialects).
/// </summary>
public static class CelSqlQueryTranslator
{
    /// <summary>
    /// Parses (and optionally uses a statically checked <see cref="CelEnv"/>) and translates a CEL expression
    /// into a parameterized <see cref="CelSqlQuery"/>.
    /// </summary>
    public static CelSqlQuery Translate(
        string expression,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateSql(
            expression, dialect, env, rootSource, stripRootVariable, policy, mapping);

    internal static CelSqlQuery TranslateCore(
        string expression,
        ICelQueryDialect dialect,
        CelEnv? env,
        string rootSource,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(dialect);

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        ParseResult parsed = effectiveEnv.Parse(expression);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new CelQueryTranslationException($"CEL parse error: {string.Join("; ", parsed.Issues)}");
        }

        if (env is not null && env.Settings.Declarations.Count > 0)
        {
            var check = env.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new CelQueryTranslationException($"CEL type check error: {string.Join("; ", check.Issues)}");
            }
        }

        return Translate(parsed.Ast, dialect, rootSource, stripRootVariable, policy, mapping);
    }

    /// <summary>
    /// Translates a parsed or checked <see cref="CelAbstractSyntax"/> into a parameterized <see cref="CelSqlQuery"/>.
    /// </summary>
    public static CelSqlQuery Translate(
        CelAbstractSyntax ast,
        ICelQueryDialect dialect,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);
        policy?.Validate(ast, stripRootVariable);

        var ctx = new TranslationContext(ast, dialect, rootSource, stripRootVariable, mapping);
        string sql = ctx.TranslatePredicate(ast.Expr);
        return new CelSqlQuery(sql, ctx.Parameters);
    }

    /// <summary>
    /// Translates a comma-separated Google AIP-160 style CEL <c>order_by</c> expression
    /// (e.g., <c>"user.age desc, user.name asc"</c>) into a SQL <c>ORDER BY</c> clause
    /// (without the leading <c>ORDER BY</c> keyword) for the specified <see cref="ICelQueryDialect"/>.
    /// </summary>
    public static string TranslateOrderBy(
        string orderBy,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateOrderBy(
            orderBy, dialect, env, rootSource, stripRootVariable, policy, mapping);

    /// <summary>
    /// Translates a comma-separated Google AIP-157 style field mask (e.g., <c>"id, user.name, user.age as age"</c>)
    /// into a SQL <c>SELECT</c> projection list (without the leading <c>SELECT</c> keyword) for the specified
    /// <see cref="ICelQueryDialect"/>, enforcing <paramref name="policy"/> and applying <paramref name="mapping"/>.
    /// </summary>
    public static string TranslateSelect(
        string fieldMask,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateSelect(
            fieldMask, dialect, env, rootSource, stripRootVariable, policy, mapping);

    /// <summary>
    /// Partially evaluates <paramref name="expression"/> against <paramref name="knownContext"/> (folding known
    /// runtime variables such as <c>user.tenantId</c> or <c>user.roles</c> into a simplified residual AST)
    /// and translates the residual predicate into a parameterized <see cref="CelSqlQuery"/>.
    /// </summary>
    public static CelSqlQuery TranslatePartial(
        string expression,
        IActivation knownContext,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentNullException.ThrowIfNull(knownContext);
        ArgumentNullException.ThrowIfNull(dialect);

        CelEnv effectiveEnv = env ?? CelEnv.Default;
        ParseResult parsed = effectiveEnv.Parse(expression);
        if (parsed.HasErrors || parsed.Ast is null)
        {
            throw new CelQueryTranslationException($"CEL parse error: {string.Join("; ", parsed.Issues)}");
        }

        if (env is not null && env.Settings.Declarations.Count > 0)
        {
            var check = env.Check(parsed.Ast);
            if (check.HasErrors)
            {
                throw new CelQueryTranslationException($"CEL type check error: {string.Join("; ", check.Issues)}");
            }
        }

        return TranslatePartial(parsed.Ast, knownContext, dialect, env, rootSource, stripRootVariable, policy, mapping);
    }

    /// <summary>
    /// Partially evaluates <paramref name="ast"/> against <paramref name="knownContext"/> and translates
    /// the simplified residual predicate into a parameterized <see cref="CelSqlQuery"/>.
    /// </summary>
    public static CelSqlQuery TranslatePartial(
        CelAbstractSyntax ast,
        IActivation knownContext,
        ICelQueryDialect dialect,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        ArgumentNullException.ThrowIfNull(knownContext);
        ArgumentNullException.ThrowIfNull(dialect);

        CelAbstractSyntax residual = CelPartialEvaluator.Fold(ast, knownContext, env);
        return Translate(residual, dialect, rootSource, stripRootVariable, policy, mapping);
    }

    /// <summary>
    /// Translates a Google AIP-160 style CEL <c>order_by</c> expression and cursor values into a deterministic
    /// keyset / cursor pagination SQL <c>WHERE</c> predicate (using SQL row-value tuple comparisons such as
    /// <c>(a, b) &lt; (@p0, @p1)</c> when supported by <paramref name="dialect"/> and all directions match, or
    /// the equivalent lexicographic disjunction otherwise).
    /// </summary>
    public static CelSqlQuery TranslateKeyset(
        string orderBy,
        IReadOnlyList<object?> cursorValues,
        ICelQueryDialect dialect,
        CelKeysetDirection direction = CelKeysetDirection.After,
        CelEnv? env = null,
        string rootSource = "c",
        string? stripRootVariable = null,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null,
        int parameterStartIndex = 0)
        => CelKeysetPaginator.TranslateCore(
            orderBy, cursorValues, dialect, direction, env, rootSource, stripRootVariable, policy, mapping, parameterStartIndex);

    internal static string TranslateOrderByCore(
        string orderBy,
        ICelQueryDialect dialect,
        CelEnv? env,
        string rootSource,
        string? stripRootVariable,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootSource);

        List<CelOrderByClause> clauses = CelOrderByParser.Parse(orderBy);
        CelEnv effectiveEnv = env ?? CelEnv.Default;
        var sb = new StringBuilder();

        for (int i = 0; i < clauses.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            CelOrderByClause clause = clauses[i];
            ParseResult parsed = effectiveEnv.Parse(clause.Expression);
            if (parsed.HasErrors || parsed.Ast is null)
            {
                throw new CelQueryTranslationException($"CEL parse error in order-by clause '{clause.Expression}': {string.Join("; ", parsed.Issues)}");
            }

            if (env is not null && env.Settings.Declarations.Count > 0)
            {
                var check = env.Check(parsed.Ast);
                if (check.HasErrors)
                {
                    throw new CelQueryTranslationException($"CEL type check error in order-by clause '{clause.Expression}': {string.Join("; ", check.Issues)}");
                }
            }

            policy?.Validate(parsed.Ast, stripRootVariable);

            var ctx = new TranslationContext(parsed.Ast, dialect, rootSource, stripRootVariable, mapping);
            string keySql = ctx.TranslateExpr(parsed.Ast.Expr, CelQueryValueKind.Unknown);
            if (ctx.Parameters.Count > 0)
            {
                throw new CelQueryTranslationException($"Parameterized literals are not supported in SQL ORDER BY clause '{clause.Expression}'.");
            }

            sb.Append(keySql).Append(clause.Descending ? " DESC" : " ASC");
        }

        return sb.ToString();
    }

    private sealed class TranslationContext(
        CelAbstractSyntax ast,
        ICelQueryDialect dialect,
        string rootSource,
        string? stripRootVariable,
        CelFieldMapping? mapping)
    {
        private readonly CelAbstractSyntax _ast = ast;
        private readonly ICelQueryDialect _dialect = dialect;
        private readonly string _rootSource = rootSource;
        private readonly string? _stripRootVariable = stripRootVariable;
        private readonly CelFieldMapping? _mapping = mapping;
        private readonly Dictionary<string, string> _iterScopes = new(StringComparer.Ordinal);
        private int _iterCounter;

        public List<CelQueryParameter> Parameters { get; } = [];

        public string TranslatePredicate(Expr expr)
        {
            // Bare boolean field path like `user.active` (but NOT has(user.email), which has TestOnly == true)
            if (expr is not SelectExpr { TestOnly: true } &&
                TryExtractPath(expr, out string source, out List<string> path) &&
                path.Count > 0)
            {
                return _dialect.FormatBooleanFieldPredicate(source, path);
            }

            if (expr is ConstExpr { Value.Kind: ConstantKind.Bool } boolConst)
            {
                return _dialect.FormatBooleanLiteral(boolConst.Value.BoolValue);
            }

            return TranslateExpr(expr, CelQueryValueKind.Boolean);
        }

        public string TranslateExpr(Expr expr, CelQueryValueKind expectedKind)
        {
            return expr switch
            {
                ConstExpr c => TranslateConstant(c.Value),
                IdentExpr id => TranslateIdent(id, expectedKind),
                SelectExpr sel => TranslateSelect(sel, expectedKind),
                CallExpr call => TranslateCall(call, expectedKind),
                ComprehensionExpr comp => TranslateComprehension(comp),
                _ => throw new CelQueryTranslationException($"Unsupported CEL expression node '{expr.GetType().Name}'."),
            };
        }

        private string TranslateConstant(CelConstant c)
        {
            return c.Kind switch
            {
                ConstantKind.Null => "NULL",
                ConstantKind.Bool => _dialect.FormatBooleanLiteral(c.BoolValue),
                ConstantKind.Int => AddParameter(c.IntValue),
                ConstantKind.Uint => AddParameter(checked((long)c.UintValue)),
                ConstantKind.Double => AddParameter(c.DoubleValue),
                ConstantKind.String => AddParameter(c.StringValue),
                _ => throw new CelQueryTranslationException($"Unsupported CEL constant kind '{c.Kind}'."),
            };
        }

        private string AddParameter(object? value)
        {
            string name = _dialect.FormatParameterName(Parameters.Count);
            Parameters.Add(new CelQueryParameter(name, value));
            return name;
        }

        private string TranslateIdent(IdentExpr id, CelQueryValueKind expectedKind)
        {
            if (_iterScopes.TryGetValue(id.Name, out string? iterAlias))
            {
                return _dialect.FormatScalarIterVar(iterAlias, ResolveKind(id, expectedKind));
            }

            if (_stripRootVariable is not null && string.Equals(id.Name, _stripRootVariable, StringComparison.Ordinal))
            {
                return _rootSource;
            }

            IReadOnlyList<string> path = _mapping is not null ? _mapping.Resolve([id.Name]) : [id.Name];
            return _dialect.FormatFieldAccess(_rootSource, path, ResolveKind(id, expectedKind));
        }

        private string TranslateSelect(SelectExpr sel, CelQueryValueKind expectedKind)
        {
            if (!TryExtractPath(sel, out string source, out List<string> path) || path.Count == 0)
            {
                throw new CelQueryTranslationException($"Cannot translate field selection '{sel.Field}' on non-path expression.");
            }

            if (sel.TestOnly)
            {
                return _dialect.FormatHasField(source, path);
            }

            return _dialect.FormatFieldAccess(source, path, ResolveKind(sel, expectedKind));
        }

        private string TranslateCall(CallExpr call, CelQueryValueKind expectedKind)
        {
            string fn = call.Function;
            int argc = call.Args.Count;

            return fn switch
            {
                "_&&_" when argc == 2 => $"({TranslatePredicate(call.Args[0])} AND {TranslatePredicate(call.Args[1])})",
                "_||_" when argc == 2 => $"({TranslatePredicate(call.Args[0])} OR {TranslatePredicate(call.Args[1])})",
                "!_" when argc == 1 => $"(NOT ({TranslatePredicate(call.Args[0])}))",
                "_==_" when argc == 2 => TranslateEquality(call.Args[0], call.Args[1], isEqual: true),
                "_!=_" when argc == 2 => TranslateEquality(call.Args[0], call.Args[1], isEqual: false),
                "_<_" or "_<=_" or "_>_" or "_>=_" when argc == 2 => TranslateOrderingComparison(fn, call.Args[0], call.Args[1]),
                "_+_" or "_-_" or "_*_" or "_/_" or "_%_" when argc == 2 => TranslateArithmetic(fn, call.Args[0], call.Args[1], expectedKind),
                "-_" when argc == 1 => $"(-{TranslateExpr(call.Args[0], ResolveKind(call.Args[0], expectedKind == CelQueryValueKind.Unknown ? CelQueryValueKind.Number : expectedKind))})",
                "_?_:_" when argc == 3 => TranslateConditional(call.Args[0], call.Args[1], call.Args[2], expectedKind),
                "_[_]" when argc == 2 => TranslateIndexer(call, expectedKind),
                "@in" when argc == 2 => TranslateIn(call.Args[0], call.Args[1]),
                "startsWith" or "endsWith" or "contains" or "startsWithIgnoreCase" or "endsWithIgnoreCase" or "containsIgnoreCase" or "matches" => TranslateStringMethod(fn, call),
                "lowerAscii" or "toLower" => TranslateStringLower(call),
                "size" => TranslateSize(call),
                _ => throw new CelQueryTranslationException($"Unsupported CEL function '{fn}' for SQL translation."),
            };
        }

        private string TranslateOrderingComparison(string fn, Expr leftExpr, Expr rightExpr)
        {
            string op = fn switch
            {
                "_<_" => "<",
                "_<=_" => "<=",
                "_>_" => ">",
                "_>=_" => ">=",
                _ => throw new InvalidOperationException(),
            };

            CelQueryValueKind inferred = InferComparisonKind(leftExpr, rightExpr);
            return $"({TranslateExpr(leftExpr, inferred)} {op} {TranslateExpr(rightExpr, inferred)})";
        }

        private string TranslateArithmetic(string fn, Expr leftExpr, Expr rightExpr, CelQueryValueKind expectedKind)
        {
            string op = fn switch
            {
                "_+_" => "+",
                "_-_" => "-",
                "_*_" => "*",
                "_/_" => "/",
                "_%_" => "%",
                _ => throw new InvalidOperationException(),
            };

            CelQueryValueKind numKind = InferComparisonKind(leftExpr, rightExpr);
            if (numKind == CelQueryValueKind.Unknown)
            {
                numKind = expectedKind is CelQueryValueKind.Integer or CelQueryValueKind.Number ? expectedKind : CelQueryValueKind.Number;
            }

            return $"({TranslateExpr(leftExpr, numKind)} {op} {TranslateExpr(rightExpr, numKind)})";
        }

        private string TranslateConditional(Expr condExpr, Expr trueExpr, Expr falseExpr, CelQueryValueKind expectedKind)
        {
            string cond = TranslatePredicate(condExpr);
            CelQueryValueKind branchKind = InferComparisonKind(trueExpr, falseExpr);
            if (branchKind == CelQueryValueKind.Unknown)
            {
                branchKind = expectedKind;
            }

            return _dialect.FormatConditional(cond, TranslateExpr(trueExpr, branchKind), TranslateExpr(falseExpr, branchKind));
        }

        private string TranslateIndexer(CallExpr call, CelQueryValueKind expectedKind)
        {
            if (TryExtractPath(call, out string src, out List<string> path) && path.Count > 0)
            {
                return _dialect.FormatFieldAccess(src, path, ResolveKind(call, expectedKind));
            }

            throw new CelQueryTranslationException("Only constant string key indexing on JSON paths is supported in SQL translation.");
        }

        private string TranslateStringMethod(string fn, CallExpr call)
        {
            Expr target = call.Target ?? (call.Args.Count == 2 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{fn}' call."));
            Expr arg = call.Target is not null ? call.Args[0] : call.Args[1];

            string targetSql = TranslateExpr(target, CelQueryValueKind.Text);
            string argSql = TranslateExpr(arg, CelQueryValueKind.Text);

            return fn switch
            {
                "startsWith" => _dialect.FormatStringStartsWith(targetSql, argSql),
                "endsWith" => _dialect.FormatStringEndsWith(targetSql, argSql),
                "contains" => _dialect.FormatStringContains(targetSql, argSql),
                "startsWithIgnoreCase" => _dialect.FormatStringStartsWithIgnoreCase(targetSql, argSql),
                "endsWithIgnoreCase" => _dialect.FormatStringEndsWithIgnoreCase(targetSql, argSql),
                "containsIgnoreCase" => _dialect.FormatStringContainsIgnoreCase(targetSql, argSql),
                "matches" => _dialect.FormatStringMatches(targetSql, argSql)
                    ?? throw new CelQueryTranslationException($"Dialect '{_dialect.Name}' does not support CEL matches() regex translation."),
                _ => throw new InvalidOperationException(),
            };
        }

        private string TranslateStringLower(CallExpr call)
        {
            Expr target = call.Target ?? (call.Args.Count == 1 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{call.Function}' call."));
            return _dialect.FormatStringLower(TranslateExpr(target, CelQueryValueKind.Text));
        }

        private string TranslateSize(CallExpr call)
        {
            Expr target = call.Target ?? (call.Args.Count == 1 ? call.Args[0] : throw new CelQueryTranslationException("Invalid 'size' call."));
            if (!TryExtractPath(target, out string src, out List<string> path) || path.Count == 0)
            {
                throw new CelQueryTranslationException("size() is only supported on JSON field paths in SQL translation.");
            }

            CelQueryValueKind kind = ResolveKind(target, CelQueryValueKind.Unknown);
            return _dialect.FormatSize(src, path, kind);
        }

        private string TranslateEquality(Expr leftExpr, Expr rightExpr, bool isEqual)
        {
            if (rightExpr is ConstExpr { Value.Kind: ConstantKind.Null })
            {
                string lhs = TranslateExpr(leftExpr, CelQueryValueKind.Unknown);
                return isEqual ? $"({lhs} IS NULL)" : $"({lhs} IS NOT NULL)";
            }

            if (leftExpr is ConstExpr { Value.Kind: ConstantKind.Null })
            {
                string rhs = TranslateExpr(rightExpr, CelQueryValueKind.Unknown);
                return isEqual ? $"({rhs} IS NULL)" : $"({rhs} IS NOT NULL)";
            }

            if (isEqual)
            {
                if (rightExpr is ConstExpr rc &&
                    TryExtractPath(leftExpr, out string leftSrc, out List<string> leftPath) &&
                    leftPath.Count > 0)
                {
                    string paramName = _dialect.FormatParameterName(Parameters.Count);
                    string? ginSql = _dialect.FormatFieldEqualityContainment(leftSrc, leftPath, paramName);
                    if (ginSql is not null)
                    {
                        Parameters.Add(new CelQueryParameter(paramName, BuildContainmentJson(leftPath, rc.Value, wrapInArray: false)));
                        return ginSql;
                    }
                }
                else if (leftExpr is ConstExpr lc &&
                    TryExtractPath(rightExpr, out string rightSrc, out List<string> rightPath) &&
                    rightPath.Count > 0)
                {
                    string paramName = _dialect.FormatParameterName(Parameters.Count);
                    string? ginSql = _dialect.FormatFieldEqualityContainment(rightSrc, rightPath, paramName);
                    if (ginSql is not null)
                    {
                        Parameters.Add(new CelQueryParameter(paramName, BuildContainmentJson(rightPath, lc.Value, wrapInArray: false)));
                        return ginSql;
                    }
                }
            }

            CelQueryValueKind inferred = InferComparisonKind(leftExpr, rightExpr);
            string left = TranslateExpr(leftExpr, inferred);
            string right = TranslateExpr(rightExpr, inferred);
            string op = isEqual ? "=" : "<>";
            return $"({left} {op} {right})";
        }

        private string TranslateIn(Expr needle, Expr haystack)
        {
            // Case 1: field in ['a', 'b', 'c'] (constant list literal)
            if (haystack is ListExpr list)
            {
                if (list.Elements.Count == 0)
                {
                    return _dialect.FormatBooleanLiteral(false);
                }

                bool hasTypedArray = TryBuildTypedArray(list.Elements, out object? typedArray, out CelQueryValueKind elemKind);
                if (!hasTypedArray)
                {
                    elemKind = InferFromExpr(list.Elements[0]);
                }

                string leftSql = TranslateExpr(needle, elemKind);

                if (hasTypedArray)
                {
                    string paramName = _dialect.FormatParameterName(Parameters.Count);
                    string? anySql = _dialect.FormatInArrayParameter(leftSql, paramName, elemKind);
                    if (anySql is not null)
                    {
                        Parameters.Add(new CelQueryParameter(paramName, typedArray));
                        return anySql;
                    }
                }

                var sb = new StringBuilder();
                sb.Append('(').Append(leftSql).Append(" IN (");
                for (int i = 0; i < list.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(TranslateExpr(list.Elements[i], elemKind));
                }

                sb.Append("))");
                return sb.ToString();
            }

            // Case 2: 'key' in obj (when haystack is statically known to be a map/object)
            CelQueryValueKind haystackKind = ResolveKind(haystack, CelQueryValueKind.Unknown);
            if (haystackKind == CelQueryValueKind.Map &&
                needle is ConstExpr { Value.Kind: ConstantKind.String } keyConst &&
                TryExtractPath(haystack, out string objSource, out List<string> objPath))
            {
                objPath.Add(keyConst.Value.StringValue);
                return _dialect.FormatHasField(objSource, objPath);
            }

            // Case 3: value in arrayField
            if (TryExtractPath(haystack, out string arrSource, out List<string> arrPath) && arrPath.Count > 0)
            {
                if (needle is ConstExpr { Value.Kind: not ConstantKind.Null } needleConst)
                {
                    string paramName = _dialect.FormatParameterName(Parameters.Count);
                    string? ginSql = _dialect.FormatArrayContainsContainment(arrSource, arrPath, paramName);
                    if (ginSql is not null)
                    {
                        Parameters.Add(new CelQueryParameter(paramName, BuildContainmentJson(arrPath, needleConst.Value, wrapInArray: true)));
                        return ginSql;
                    }
                }

                CelQueryValueKind needleKind = InferFromExpr(needle);
                string valueSql = TranslateExpr(needle, needleKind);
                return _dialect.FormatArrayContains(arrSource, arrPath, valueSql, needleKind);
            }

            throw new CelQueryTranslationException("Unsupported 'in' expression for SQL translation.");
        }

        private string TranslateComprehension(ComprehensionExpr comp)
        {
            // Recognize standard CEL macros:
            //   exists(x, pred): AccuInit == false, LoopStep == (accu || pred)
            //   all(x, pred):    AccuInit == true,  LoopStep == (accu && pred)
            bool isExists = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: false } }
                && comp.LoopStep is CallExpr { Function: "_||_", Args.Count: 2 };

            bool isAll = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: true } }
                && comp.LoopStep is CallExpr { Function: "_&&_", Args.Count: 2 };

            if (!isExists && !isAll)
            {
                throw new CelQueryTranslationException("Only exists() and all() comprehensions are supported in SQL translation.");
            }

            if (!TryExtractPath(comp.IterRange, out string source, out List<string> arrayPath) || arrayPath.Count == 0)
            {
                throw new CelQueryTranslationException("Comprehensions are only supported over JSON array field paths in SQL translation.");
            }

            var stepCall = (CallExpr)comp.LoopStep;
            Expr predicateExpr = stepCall.Args[0] is IdentExpr id0 && string.Equals(id0.Name, comp.AccuVar, StringComparison.Ordinal)
                ? stepCall.Args[1]
                : stepCall.Args[0];

            string iterAlias = $"_e{_iterCounter++}";
            string? previousAlias = _iterScopes.TryGetValue(comp.IterVar, out string? existing) ? existing : null;
            _iterScopes[comp.IterVar] = iterAlias;

            try
            {
                string predSql = TranslatePredicate(predicateExpr);
                return isExists
                    ? _dialect.FormatExistsComprehension(source, arrayPath, iterAlias, predSql)
                    : _dialect.FormatAllComprehension(source, arrayPath, iterAlias, predSql);
            }
            finally
            {
                if (previousAlias is not null)
                {
                    _iterScopes[comp.IterVar] = previousAlias;
                }
                else
                {
                    _iterScopes.Remove(comp.IterVar);
                }
            }
        }

        private bool TryExtractPath(Expr expr, out string source, out List<string> segments)
        {
            segments = new List<string>(4);
            if (!CollectPath(expr, segments, out source))
            {
                return false;
            }

            if (_mapping is not null && segments.Count > 0 && string.Equals(source, _rootSource, StringComparison.Ordinal))
            {
                IReadOnlyList<string> resolved = _mapping.Resolve(segments);
                if (!ReferenceEquals(resolved, segments))
                {
                    segments = [.. resolved];
                }
            }

            return true;
        }

        private bool CollectPath(Expr expr, List<string> segments, out string source)
        {
            switch (expr)
            {
                case IdentExpr id:
                    if (_iterScopes.TryGetValue(id.Name, out string? iterAlias))
                    {
                        source = iterAlias;
                        return true;
                    }

                    if (_stripRootVariable is not null && string.Equals(id.Name, _stripRootVariable, StringComparison.Ordinal))
                    {
                        source = _rootSource;
                        return true;
                    }

                    source = _rootSource;
                    segments.Add(id.Name);
                    return true;

                case SelectExpr sel:
                    if (!CollectPath(sel.Operand, segments, out source))
                    {
                        return false;
                    }

                    segments.Add(sel.Field);
                    return true;

                case CallExpr { Function: "_[_]", Args.Count: 2 } idx when idx.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } keyConst:
                    if (!CollectPath(idx.Args[0], segments, out source))
                    {
                        return false;
                    }

                    segments.Add(keyConst.Value.StringValue);
                    return true;

                default:
                    source = string.Empty;
                    return false;
            }
        }

        private static string BuildContainmentJson(List<string> path, CelConstant value, bool wrapInArray)
        {
            var buffer = new ArrayBufferWriter<byte>(64);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                for (int i = 0; i < path.Count; i++)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName(path[i]);
                }

                if (wrapInArray)
                {
                    writer.WriteStartArray();
                }

                switch (value.Kind)
                {
                    case ConstantKind.Bool:
                        writer.WriteBooleanValue(value.BoolValue);
                        break;
                    case ConstantKind.Int:
                        writer.WriteNumberValue(value.IntValue);
                        break;
                    case ConstantKind.Uint:
                        writer.WriteNumberValue(value.UintValue);
                        break;
                    case ConstantKind.Double:
                        writer.WriteNumberValue(value.DoubleValue);
                        break;
                    case ConstantKind.String:
                        writer.WriteStringValue(value.StringValue);
                        break;
                    default:
                        writer.WriteNullValue();
                        break;
                }

                if (wrapInArray)
                {
                    writer.WriteEndArray();
                }

                for (int i = 0; i < path.Count; i++)
                {
                    writer.WriteEndObject();
                }
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        private static bool TryBuildTypedArray(
            IReadOnlyList<Expr> elements,
            out object? typedArray,
            out CelQueryValueKind elementKind)
        {
            typedArray = null;
            elementKind = CelQueryValueKind.Unknown;

            if (elements.Count == 0 || elements[0] is not ConstExpr first)
            {
                return false;
            }

            switch (first.Value.Kind)
            {
                case ConstantKind.String:
                    {
                        string[] arr = new string[elements.Count];
                        for (int i = 0; i < elements.Count; i++)
                        {
                            if (elements[i] is not ConstExpr { Value.Kind: ConstantKind.String } c)
                            {
                                return false;
                            }

                            arr[i] = c.Value.StringValue;
                        }

                        typedArray = arr;
                        elementKind = CelQueryValueKind.Text;
                        return true;
                    }

                case ConstantKind.Bool:
                    {
                        bool[] arr = new bool[elements.Count];
                        for (int i = 0; i < elements.Count; i++)
                        {
                            if (elements[i] is not ConstExpr { Value.Kind: ConstantKind.Bool } c)
                            {
                                return false;
                            }

                            arr[i] = c.Value.BoolValue;
                        }

                        typedArray = arr;
                        elementKind = CelQueryValueKind.Boolean;
                        return true;
                    }

                case ConstantKind.Int:
                case ConstantKind.Double:
                    {
                        bool hasDouble = false;
                        for (int i = 0; i < elements.Count; i++)
                        {
                            if (elements[i] is not ConstExpr c)
                            {
                                return false;
                            }

                            if (c.Value.Kind == ConstantKind.Double)
                            {
                                hasDouble = true;
                            }
                            else if (c.Value.Kind != ConstantKind.Int)
                            {
                                return false;
                            }
                        }

                        if (hasDouble)
                        {
                            double[] arr = new double[elements.Count];
                            for (int i = 0; i < elements.Count; i++)
                            {
                                CelConstant v = ((ConstExpr)elements[i]).Value;
                                arr[i] = v.Kind == ConstantKind.Double ? v.DoubleValue : v.IntValue;
                            }

                            typedArray = arr;
                            elementKind = CelQueryValueKind.Number;
                            return true;
                        }
                        else
                        {
                            long[] arr = new long[elements.Count];
                            for (int i = 0; i < elements.Count; i++)
                            {
                                arr[i] = ((ConstExpr)elements[i]).Value.IntValue;
                            }

                            typedArray = arr;
                            elementKind = CelQueryValueKind.Number;
                            return true;
                        }
                    }

                default:
                    return false;
            }
        }

        private CelQueryValueKind InferComparisonKind(Expr left, Expr right)
        {
            CelQueryValueKind l = InferFromExpr(left);
            CelQueryValueKind r = InferFromExpr(right);

            if (l == CelQueryValueKind.Unknown)
            {
                return r;
            }

            if (r == CelQueryValueKind.Unknown)
            {
                return l;
            }

            if ((l == CelQueryValueKind.Integer && r == CelQueryValueKind.Number) ||
                (l == CelQueryValueKind.Number && r == CelQueryValueKind.Integer))
            {
                return CelQueryValueKind.Number;
            }

            return l;
        }

        private CelQueryValueKind InferFromExpr(Expr expr)
        {
            if (expr is ConstExpr c)
            {
                return c.Value.Kind switch
                {
                    ConstantKind.Null => CelQueryValueKind.Null,
                    ConstantKind.Bool => CelQueryValueKind.Boolean,
                    ConstantKind.Int or ConstantKind.Uint or ConstantKind.Double => CelQueryValueKind.Number,
                    ConstantKind.String => CelQueryValueKind.Text,
                    _ => CelQueryValueKind.Unknown,
                };
            }

            return ResolveKind(expr, CelQueryValueKind.Unknown);
        }

        private CelQueryValueKind ResolveKind(Expr expr, CelQueryValueKind fallback)
        {
            if (_ast.TypeMap is not null && _ast.TypeMap.TryGetValue(expr.Id, out CelType? celType))
            {
                CelQueryValueKind mapped = celType.Kind switch
                {
                    CelTypeKind.Bool => CelQueryValueKind.Boolean,
                    CelTypeKind.Int or CelTypeKind.Uint => CelQueryValueKind.Integer,
                    CelTypeKind.Double => CelQueryValueKind.Number,
                    CelTypeKind.String => CelQueryValueKind.Text,
                    CelTypeKind.List => CelQueryValueKind.Array,
                    CelTypeKind.Map or CelTypeKind.Struct => CelQueryValueKind.Map,
                    CelTypeKind.Null => CelQueryValueKind.Null,
                    _ => CelQueryValueKind.Unknown,
                };

                if (mapped != CelQueryValueKind.Unknown)
                {
                    return mapped;
                }
            }

            return fallback;
        }
    }
}
