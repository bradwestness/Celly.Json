using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Celly.Ast;
using Celly.Parsing;

namespace Celly.Json.Query;

/// <summary>
/// Zero-dependency translator that converts CEL filter expressions (<see cref="CelAbstractSyntax"/>)
/// into MongoDB JSON filter documents directly via <see cref="Utf8JsonWriter"/>.
/// </summary>
public static class MongoFilterTranslator
{
    private const int MaxPooledBufferCapacity = 64 * 1024;

    [ThreadStatic]
    private static ArrayBufferWriter<byte>? t_buffer;

    private static ArrayBufferWriter<byte> RentBuffer()
    {
        ArrayBufferWriter<byte>? buf = t_buffer;
        if (buf is null)
        {
            return new ArrayBufferWriter<byte>(256);
        }

        t_buffer = null;
        buf.ResetWrittenCount();
        return buf;
    }

    private static void ReturnBuffer(ArrayBufferWriter<byte> buffer)
    {
        if (buffer.Capacity <= MaxPooledBufferCapacity)
        {
            buffer.ResetWrittenCount();
            t_buffer = buffer;
        }
    }

    /// <summary>
    /// Parses (and optionally checks) a CEL expression and translates it into a MongoDB JSON filter string.
    /// </summary>
    public static string Translate(
        string expression,
        CelEnv? env = null,
        string? stripRootVariable = null,
        JsonWriterOptions writerOptions = default,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null,
        CelQueryCache? cache = null)
        => (cache ?? CelQueryCache.Default).GetOrTranslateMongo(
            expression, env, stripRootVariable, writerOptions, policy, mapping);

    internal static string TranslateCore(
        string expression,
        CelEnv? env,
        string? stripRootVariable,
        JsonWriterOptions writerOptions,
        CelQueryPolicy? policy,
        CelFieldMapping? mapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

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

        return Translate(parsed.Ast, stripRootVariable, writerOptions, policy, mapping);
    }

    /// <summary>
    /// Translates a parsed or checked <see cref="CelAbstractSyntax"/> into a MongoDB JSON filter string.
    /// </summary>
    public static string Translate(
        CelAbstractSyntax ast,
        string? stripRootVariable = null,
        JsonWriterOptions writerOptions = default,
        CelQueryPolicy? policy = null,
        CelFieldMapping? mapping = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        policy?.Validate(ast, stripRootVariable);

        ArrayBufferWriter<byte> buffer = RentBuffer();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer, writerOptions))
            {
                var translator = new Translator(writer, stripRootVariable, mapping);
                translator.WritePredicate(ast.Expr);
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        finally
        {
            ReturnBuffer(buffer);
        }
    }

    private sealed class Translator(Utf8JsonWriter writer, string? stripRootVariable, CelFieldMapping? mapping)
    {
        private readonly Utf8JsonWriter _writer = writer;
        private readonly string? _stripRootVariable = stripRootVariable;
        private readonly CelFieldMapping? _mapping = mapping;
        private string? _elemMatchVar;

        public void WritePredicate(Expr expr)
        {
            if (expr is SelectExpr { TestOnly: true } hasSel)
            {
                if (!TryGetDotPath(hasSel, out string hasPath))
                {
                    throw new CelQueryTranslationException("has() requires a JSON field path.");
                }

                _writer.WriteStartObject();
                _writer.WriteStartObject(hasPath);
                _writer.WriteBoolean("$exists", true);
                _writer.WriteEndObject();
                _writer.WriteEndObject();
                return;
            }

            // Bare boolean field: user.active -> { "user.active": true }
            if (TryGetDotPath(expr, out string fieldPath))
            {
                _writer.WriteStartObject();
                _writer.WriteBoolean(fieldPath, true);
                _writer.WriteEndObject();
                return;
            }

            if (expr is CallExpr call)
            {
                WriteCallPredicate(call);
                return;
            }

            if (expr is ComprehensionExpr comp)
            {
                WriteComprehension(comp);
                return;
            }

            if (expr is ConstExpr { Value.Kind: ConstantKind.Bool } bc)
            {
                _writer.WriteStartObject();
                if (!bc.Value.BoolValue)
                {
                    _writer.WriteStartArray("$and");
                    _writer.WriteStartObject();
                    _writer.WriteBoolean("$expr", false);
                    _writer.WriteEndObject();
                    _writer.WriteEndArray();
                }

                _writer.WriteEndObject();
                return;
            }

            throw new CelQueryTranslationException($"Unsupported CEL expression '{expr.GetType().Name}' for MongoDB filter translation.");
        }

        private void WriteCallPredicate(CallExpr call)
        {
            switch (call.Function)
            {
                case "_&&_" when call.Args.Count == 2:
                    _writer.WriteStartObject();
                    _writer.WriteStartArray("$and");
                    WritePredicate(call.Args[0]);
                    WritePredicate(call.Args[1]);
                    _writer.WriteEndArray();
                    _writer.WriteEndObject();
                    return;

                case "_||_" when call.Args.Count == 2:
                    _writer.WriteStartObject();
                    _writer.WriteStartArray("$or");
                    WritePredicate(call.Args[0]);
                    WritePredicate(call.Args[1]);
                    _writer.WriteEndArray();
                    _writer.WriteEndObject();
                    return;

                case "!_" when call.Args.Count == 1:
                    _writer.WriteStartObject();
                    _writer.WriteStartArray("$nor");
                    WritePredicate(call.Args[0]);
                    _writer.WriteEndArray();
                    _writer.WriteEndObject();
                    return;

                case "_==_" or "_!=_" or "_<_" or "_<=_" or "_>_" or "_>=_" when call.Args.Count == 2:
                    WriteComparison(call.Function, call.Args[0], call.Args[1]);
                    return;

                case "@in" when call.Args.Count == 2:
                    WriteIn(call.Args[0], call.Args[1]);
                    return;

                case "startsWith" or "endsWith" or "contains" or "startsWithIgnoreCase" or "endsWithIgnoreCase" or "containsIgnoreCase" or "matches":
                    WriteStringMatch(call);
                    return;

                default:
                    throw new CelQueryTranslationException($"Unsupported CEL function '{call.Function}' for MongoDB filter translation.");
            }
        }

        private void WriteComparison(string op, Expr left, Expr right)
        {
            // size(arr) == N -> { "arr": { "$size": N } }
            if (op == "_==_" && TryExtractSizeCall(left, out string sizePath) && right is ConstExpr { Value.Kind: ConstantKind.Int } sizeConst)
            {
                _writer.WriteStartObject();
                _writer.WriteStartObject(sizePath);
                _writer.WriteNumber("$size", sizeConst.Value.IntValue);
                _writer.WriteEndObject();
                _writer.WriteEndObject();
                return;
            }

            string path;
            CelConstant literal;
            string effectiveOp = op;

            if (TryGetDotPath(left, out string leftPath) && right is ConstExpr rightConst)
            {
                path = leftPath;
                literal = rightConst.Value;
            }
            else if (left is ConstExpr leftConst && TryGetDotPath(right, out string rightPath))
            {
                path = rightPath;
                literal = leftConst.Value;
                effectiveOp = FlipOperator(op);
            }
            else
            {
                throw new CelQueryTranslationException("MongoDB filter comparisons require a field path compared against a constant value.");
            }

            _writer.WriteStartObject();
            if (effectiveOp == "_==_")
            {
                WritePropertyConstant(path, literal);
            }
            else
            {
                string mongoOp = effectiveOp switch
                {
                    "_!=_" => "$ne",
                    "_<_" => "$lt",
                    "_<=_" => "$lte",
                    "_>_" => "$gt",
                    "_>=_" => "$gte",
                    _ => throw new InvalidOperationException(),
                };

                _writer.WriteStartObject(path);
                WritePropertyConstant(mongoOp, literal);
                _writer.WriteEndObject();
            }

            _writer.WriteEndObject();
        }

        private void WriteIn(Expr needle, Expr haystack)
        {
            // field in ['a', 'b'] -> { "field": { "$in": ["a", "b"] } }
            if (haystack is ListExpr list && TryGetDotPath(needle, out string fieldPath))
            {
                _writer.WriteStartObject();
                _writer.WriteStartObject(fieldPath);
                _writer.WriteStartArray("$in");
                foreach (Expr el in list.Elements)
                {
                    if (el is not ConstExpr c)
                    {
                        throw new CelQueryTranslationException("MongoDB $in requires constant list elements.");
                    }

                    WriteConstantValue(c.Value);
                }

                _writer.WriteEndArray();
                _writer.WriteEndObject();
                _writer.WriteEndObject();
                return;
            }

            // 'admin' in user.roles -> { "user.roles": "admin" }
            if (needle is ConstExpr needleConst && TryGetDotPath(haystack, out string arrayPath))
            {
                _writer.WriteStartObject();
                WritePropertyConstant(arrayPath, needleConst.Value);
                _writer.WriteEndObject();
                return;
            }

            throw new CelQueryTranslationException("Unsupported 'in' expression for MongoDB filter translation.");
        }

        private void WriteStringMatch(CallExpr call)
        {
            Expr target = call.Target ?? (call.Args.Count == 2 ? call.Args[0] : throw new CelQueryTranslationException($"Invalid '{call.Function}' call."));
            Expr arg = call.Target is not null ? call.Args[0] : call.Args[1];

            if (!TryGetDotPath(target, out string path) || arg is not ConstExpr { Value.Kind: ConstantKind.String } strConst)
            {
                throw new CelQueryTranslationException($"MongoDB '{call.Function}' requires a field path and constant string argument.");
            }

            bool isRegex = call.Function == "matches";
            bool ignoreCase = call.Function is "startsWithIgnoreCase" or "endsWithIgnoreCase" or "containsIgnoreCase";
            string rawValue = strConst.Value.StringValue;
            string pattern = isRegex
                ? rawValue
                : BuildEscapedRegexPattern(call.Function, Regex.Escape(rawValue));

            _writer.WriteStartObject();
            _writer.WriteStartObject(path);
            _writer.WriteString("$regex", pattern);
            if (ignoreCase)
            {
                _writer.WriteString("$options", "i");
            }

            _writer.WriteEndObject();
            _writer.WriteEndObject();
        }

        private static string BuildEscapedRegexPattern(string fn, string escaped) => fn switch
        {
            "startsWith" or "startsWithIgnoreCase" => "^" + escaped,
            "endsWith" or "endsWithIgnoreCase" => escaped + "$",
            "contains" or "containsIgnoreCase" => escaped,
            _ => throw new InvalidOperationException(),
        };

        private void WriteComprehension(ComprehensionExpr comp)
        {
            bool isExists = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: false } }
                && comp.LoopStep is CallExpr { Function: "_||_", Args.Count: 2 };

            bool isAll = comp.AccuInit is ConstExpr { Value: { Kind: ConstantKind.Bool, BoolValue: true } }
                && comp.LoopStep is CallExpr { Function: "_&&_", Args.Count: 2 };

            if (!isExists && !isAll)
            {
                throw new CelQueryTranslationException("Only exists() and all() comprehensions are supported for MongoDB filters.");
            }

            if (!TryGetDotPath(comp.IterRange, out string arrayPath))
            {
                throw new CelQueryTranslationException("Comprehensions require a JSON array field path.");
            }

            var stepCall = (CallExpr)comp.LoopStep;
            Expr predicateExpr = stepCall.Args[0] is IdentExpr id0 && string.Equals(id0.Name, comp.AccuVar, StringComparison.Ordinal)
                ? stepCall.Args[1]
                : stepCall.Args[0];

            string? prevElemVar = _elemMatchVar;
            _elemMatchVar = comp.IterVar;
            try
            {
                _writer.WriteStartObject();
                _writer.WriteStartObject(arrayPath);
                if (isExists)
                {
                    _writer.WritePropertyName("$elemMatch");
                    WritePredicate(predicateExpr);
                }
                else
                {
                    // all(x, P(x)) == !exists(x, !P(x))
                    _writer.WriteStartObject("$not");
                    _writer.WriteStartObject("$elemMatch");
                    _writer.WriteStartArray("$nor");
                    WritePredicate(predicateExpr);
                    _writer.WriteEndArray();
                    _writer.WriteEndObject();
                    _writer.WriteEndObject();
                }

                _writer.WriteEndObject();
                _writer.WriteEndObject();
            }
            finally
            {
                _elemMatchVar = prevElemVar;
            }
        }

        private bool TryExtractSizeCall(Expr expr, out string path)
        {
            if (expr is CallExpr { Function: "size" } call)
            {
                Expr? target = call.Target ?? (call.Args.Count == 1 ? call.Args[0] : null);
                if (target is not null && TryGetDotPath(target, out path))
                {
                    return true;
                }
            }

            path = string.Empty;
            return false;
        }

        private bool TryGetDotPath(Expr expr, out string dotPath)
        {
            var parts = new List<string>();
            if (!CollectPath(expr, parts) || parts.Count == 0)
            {
                dotPath = string.Empty;
                return false;
            }

            dotPath = string.Join('.', parts);
            if (_mapping is not null && _elemMatchVar is null)
            {
                dotPath = _mapping.ResolveDotPath(dotPath);
            }

            return true;
        }

        private bool CollectPath(Expr expr, List<string> parts)
        {
            switch (expr)
            {
                case IdentExpr id:
                    if (_elemMatchVar is not null && string.Equals(id.Name, _elemMatchVar, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    if (_stripRootVariable is not null && string.Equals(id.Name, _stripRootVariable, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    parts.Add(id.Name);
                    return true;

                case SelectExpr sel:
                    if (!CollectPath(sel.Operand, parts))
                    {
                        return false;
                    }

                    parts.Add(sel.Field);
                    return true;

                case CallExpr { Function: "_[_]", Args.Count: 2 } idx when idx.Args[1] is ConstExpr { Value.Kind: ConstantKind.String } keyConst:
                    if (!CollectPath(idx.Args[0], parts))
                    {
                        return false;
                    }

                    parts.Add(keyConst.Value.StringValue);
                    return true;

                default:
                    return false;
            }
        }

        private void WritePropertyConstant(string propertyName, CelConstant c)
        {
            _writer.WritePropertyName(propertyName);
            WriteConstantValue(c);
        }

        private void WriteConstantValue(CelConstant c)
        {
            switch (c.Kind)
            {
                case ConstantKind.Null:
                    _writer.WriteNullValue();
                    break;
                case ConstantKind.Bool:
                    _writer.WriteBooleanValue(c.BoolValue);
                    break;
                case ConstantKind.Int:
                    _writer.WriteNumberValue(c.IntValue);
                    break;
                case ConstantKind.Uint:
                    _writer.WriteNumberValue(c.UintValue);
                    break;
                case ConstantKind.Double:
                    _writer.WriteNumberValue(c.DoubleValue);
                    break;
                case ConstantKind.String:
                    _writer.WriteStringValue(c.StringValue);
                    break;
                default:
                    throw new CelQueryTranslationException($"Unsupported constant kind '{c.Kind}' for MongoDB filter.");
            }
        }

        private static string FlipOperator(string op) => op switch
        {
            "_<_" => "_>_",
            "_<=_" => "_>=_",
            "_>_" => "_<_",
            "_>=_" => "_<=_",
            _ => op,
        };
    }
}
