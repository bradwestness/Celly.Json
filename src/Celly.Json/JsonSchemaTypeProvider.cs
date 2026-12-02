using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Celly.Checking;
using Celly.Providers;
using Celly.Types;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// An <see cref="ITypeProvider"/> compiled from a JSON Schema (Draft-07 / Draft 2020-12),
/// enabling compile-time CEL static type checking (<see cref="CelEnv.Check"/>),
/// schema-driven cost estimation (<see cref="CostEstimator"/>), and format-aware runtime decoding
/// (<see cref="CreateJsonOptions"/>) with zero external dependencies.
/// </summary>
public sealed class JsonSchemaTypeProvider : ITypeProvider
{
    private sealed class StructSchema
    {
        public Dictionary<string, CelType> Fields { get; } = new(StringComparer.Ordinal);
        public List<(Regex Pattern, CelType ValueType)>? PatternProperties { get; set; }
        public CelType? AdditionalPropertiesType { get; set; }
    }

    private readonly Dictionary<string, StructSchema> _structs;
    private readonly IReadOnlyDictionary<string, JsonStringFormat>? _fieldFormats;
    private readonly ITypeProvider? _fallback;

    private JsonSchemaTypeProvider(
        Dictionary<string, StructSchema> structs,
        CelType rootType,
        IReadOnlyList<VariableDecl> rootDeclarations,
        JsonSchemaCostEstimator costEstimator,
        IReadOnlyDictionary<string, JsonStringFormat>? fieldFormats,
        ITypeProvider? fallback)
    {
        _structs = structs;
        RootType = rootType;
        RootDeclarations = rootDeclarations;
        CostEstimator = costEstimator;
        _fieldFormats = fieldFormats;
        _fallback = fallback;
    }

    /// <summary>
    /// Gets the resolved CEL type of the root JSON Schema.
    /// </summary>
    public CelType RootType { get; }

    /// <summary>
    /// Gets the top-level <see cref="VariableDecl"/> entries derived from the root object schema's
    /// <c>properties</c> (empty if the root schema is not an object with <c>properties</c>).
    /// </summary>
    public IReadOnlyList<VariableDecl> RootDeclarations { get; }

    /// <summary>
    /// Gets a static <see cref="JsonSchemaCostEstimator"/> populated from the schema's
    /// <c>maxLength</c>/<c>maxItems</c>/<c>maxProperties</c> bounds.
    /// </summary>
    public JsonSchemaCostEstimator CostEstimator { get; }

    /// <summary>
    /// Creates a <see cref="CelJsonOptions"/> instance configured with any format mappings
    /// discovered when <see cref="JsonSchemaOptions.MapFormats"/> was enabled.
    /// </summary>
    public CelJsonOptions CreateJsonOptions(CelJsonOptions? baseOptions = null)
    {
        CelJsonOptions src = baseOptions ?? CelJsonOptions.Default;
        if (_fieldFormats is null || _fieldFormats.Count == 0)
        {
            return src;
        }

        return new CelJsonOptions
        {
            NumberHandling = src.NumberHandling,
            PropertyNameComparison = src.PropertyNameComparison,
            FieldFormats = _fieldFormats,
        };
    }

    /// <summary>
    /// NativeAOT-safe factory that exports a JSON Schema from a <see cref="JsonTypeInfo{T}"/>
    /// (typically from a <see cref="System.Text.Json.Serialization.JsonSerializerContext"/>) and compiles it
    /// into a <see cref="JsonSchemaTypeProvider"/>.
    /// </summary>
    public static JsonSchemaTypeProvider FromTypeInfo<T>(
        JsonTypeInfo<T> typeInfo,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        ITypeProvider? fallback = null,
        JsonSchemaExporterOptions? exporterOptions = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        JsonNode schemaNode = JsonSchemaExporter.GetJsonSchemaAsNode(typeInfo, exporterOptions);
        using JsonDocument doc = JsonDocument.Parse(schemaNode.ToJsonString());
        return FromSchema(doc.RootElement, jsonOptions, schemaOptions, fallback);
    }

    /// <summary>
    /// Parses a JSON Schema string into a <see cref="JsonSchemaTypeProvider"/>.
    /// </summary>
    public static JsonSchemaTypeProvider FromJson(
        string jsonSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        ITypeProvider? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(jsonSchema);
        using JsonDocument doc = JsonDocument.Parse(jsonSchema);
        return FromSchema(doc.RootElement, jsonOptions, schemaOptions, fallback);
    }

    /// <summary>
    /// Compiles a <see cref="JsonElement"/> JSON Schema into a <see cref="JsonSchemaTypeProvider"/>.
    /// </summary>
    public static JsonSchemaTypeProvider FromSchema(
        JsonElement rootSchema,
        CelJsonOptions? jsonOptions = null,
        JsonSchemaOptions? schemaOptions = null,
        ITypeProvider? fallback = null)
    {
        var compiler = new SchemaCompiler(
            rootSchema,
            jsonOptions ?? CelJsonOptions.Default,
            schemaOptions ?? JsonSchemaOptions.Default);

        CelType rootType = compiler.CompileSchema(rootSchema, "$root", costPath: string.Empty, fieldName: null);
        var decls = new List<VariableDecl>();

        if (rootType.Kind == CelTypeKind.Struct && compiler.Structs.TryGetValue(rootType.Name, out StructSchema? rootStruct))
        {
            foreach (KeyValuePair<string, CelType> kvp in rootStruct.Fields)
            {
                decls.Add(new VariableDecl(kvp.Key, kvp.Value));
            }
        }

        var estimator = new JsonSchemaCostEstimator(compiler.SizeEstimates, compiler.ItemFallbackSizes);
        IReadOnlyDictionary<string, JsonStringFormat>? formats = compiler.FieldFormats.Count > 0
            ? compiler.FieldFormats
            : null;

        return new JsonSchemaTypeProvider(compiler.Structs, rootType, decls, estimator, formats, fallback);
    }

    /// <inheritdoc />
    public CelType? FindStructType(string name)
    {
        if (_structs.ContainsKey(name))
        {
            return CelType.Struct(name);
        }

        return _fallback?.FindStructType(name);
    }

    /// <inheritdoc />
    public CelType? FindStructFieldType(string messageName, string fieldName)
    {
        if (_structs.TryGetValue(messageName, out StructSchema? schema))
        {
            if (schema.Fields.TryGetValue(fieldName, out CelType? fieldType))
            {
                return fieldType;
            }

            if (schema.PatternProperties is not null)
            {
                foreach ((Regex pattern, CelType valueType) in schema.PatternProperties)
                {
                    if (pattern.IsMatch(fieldName))
                    {
                        return valueType;
                    }
                }
            }

            return schema.AdditionalPropertiesType;
        }

        return _fallback?.FindStructFieldType(messageName, fieldName);
    }

    /// <inheritdoc />
    public CelValue? FindIdent(string name) => _fallback?.FindIdent(name);

    /// <inheritdoc />
    public CelValue NewValue(string messageName, IReadOnlyList<KeyValuePair<string, CelValue>> fields)
    {
        if (_structs.ContainsKey(messageName))
        {
            var pairs = new KeyValuePair<CelValue, CelValue>[fields.Count];
            for (int i = 0; i < fields.Count; i++)
            {
                pairs[i] = new KeyValuePair<CelValue, CelValue>(StringValue.Of(fields[i].Key), fields[i].Value);
            }

            return MapValue.Build(pairs);
        }

        if (_fallback is not null)
        {
            return _fallback.NewValue(messageName, fields);
        }

        return ErrorValue.NoSuchAttribute(messageName);
    }

    private sealed class SchemaCompiler(JsonElement root, CelJsonOptions jsonOptions, JsonSchemaOptions schemaOptions)
    {
        private readonly JsonElement _root = root;
        private readonly CelJsonOptions _jsonOptions = jsonOptions;
        private readonly JsonSchemaOptions _schemaOptions = schemaOptions;
        private readonly Dictionary<string, CelType> _refCache = new(StringComparer.Ordinal);

        public Dictionary<string, StructSchema> Structs { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, SizeEstimate> SizeEstimates { get; } = new(StringComparer.Ordinal);
        public Dictionary<CelTypeKind, SizeEstimate> ItemFallbackSizes { get; } = [];
        public Dictionary<string, JsonStringFormat> FieldFormats { get; } = new(StringComparer.Ordinal);

        public CelType CompileSchema(JsonElement schema, string path, string costPath, string? fieldName)
        {
            if (schema.ValueKind == JsonValueKind.True)
            {
                return CelType.Dyn;
            }

            if (schema.ValueKind != JsonValueKind.Object)
            {
                return CelType.Dyn;
            }

            RecordSizeBounds(schema, costPath);

            // 1. Local $ref resolution (e.g., "#/$defs/Address" or "#/definitions/Address")
            if (schema.TryGetProperty("$ref", out JsonElement refElem) &&
                refElem.ValueKind == JsonValueKind.String &&
                refElem.GetString() is { } refStr)
            {
                return ResolveRef(refStr, costPath, fieldName);
            }

            // 2. allOf merging
            if (schema.TryGetProperty("allOf", out JsonElement allOfElem) && allOfElem.ValueKind == JsonValueKind.Array)
            {
                return CompileAllOf(schema, allOfElem, path, costPath);
            }

            // 3. anyOf / oneOf (handles nullable unions cleanly)
            if (schema.TryGetProperty("anyOf", out JsonElement anyOfElem) && anyOfElem.ValueKind == JsonValueKind.Array)
            {
                return CompileUnion(anyOfElem, path, costPath, fieldName);
            }

            if (schema.TryGetProperty("oneOf", out JsonElement oneOfElem) && oneOfElem.ValueKind == JsonValueKind.Array)
            {
                return CompileUnion(oneOfElem, path, costPath, fieldName);
            }

            // 4. Explicit "type" keyword
            if (schema.TryGetProperty("type", out JsonElement typeElem))
            {
                if (typeElem.ValueKind == JsonValueKind.String && typeElem.GetString() is { } typeStr)
                {
                    return CompileTypedSchema(typeStr, schema, path, costPath, fieldName);
                }

                if (typeElem.ValueKind == JsonValueKind.Array)
                {
                    return CompileTypeArray(typeElem, schema, path, costPath, fieldName);
                }
            }

            // 5. Implicit object / array / enum / const when "type" is omitted
            return CompileImplicitSchema(schema, path, costPath);
        }

        private CelType CompileImplicitSchema(JsonElement schema, string path, string costPath)
        {
            if (schema.TryGetProperty("properties", out _) ||
                schema.TryGetProperty("additionalProperties", out _) ||
                schema.TryGetProperty("patternProperties", out _) ||
                schema.TryGetProperty("dependentRequired", out _))
            {
                return CompileObject(schema, path, costPath);
            }

            if (schema.TryGetProperty("items", out _))
            {
                return CompileArray(schema, path, costPath);
            }

            if (schema.TryGetProperty("const", out JsonElement constElem))
            {
                return InferFromLiteral(constElem);
            }

            if (schema.TryGetProperty("enum", out JsonElement enumElem) && enumElem.ValueKind == JsonValueKind.Array)
            {
                return InferFromEnum(enumElem);
            }

            return CelType.Dyn;
        }

        private void RecordSizeBounds(JsonElement schema, string costPath)
        {
            bool isArrayItem = costPath.EndsWith("[]", StringComparison.Ordinal);

            if (TryGetUInt64Property(schema, "maxLength", out ulong maxLen))
            {
                TryGetUInt64Property(schema, "minLength", out ulong minLen);
                var est = new SizeEstimate(Math.Min(minLen, maxLen), maxLen);
                SizeEstimates[costPath] = est;
                if (isArrayItem)
                {
                    RecordItemFallback(CelTypeKind.String, est);
                }
            }
            else if (TryGetUInt64Property(schema, "maxItems", out ulong maxItems))
            {
                TryGetUInt64Property(schema, "minItems", out ulong minItems);
                var est = new SizeEstimate(Math.Min(minItems, maxItems), maxItems);
                SizeEstimates[costPath] = est;
                if (isArrayItem)
                {
                    RecordItemFallback(CelTypeKind.List, est);
                }
            }
            else if (TryGetUInt64Property(schema, "maxProperties", out ulong maxProps))
            {
                TryGetUInt64Property(schema, "minProperties", out ulong minProps);
                var est = new SizeEstimate(Math.Min(minProps, maxProps), maxProps);
                SizeEstimates[costPath] = est;
                if (isArrayItem)
                {
                    RecordItemFallback(CelTypeKind.Map, est);
                }
            }
        }

        private void RecordItemFallback(CelTypeKind kind, SizeEstimate est)
        {
            if (ItemFallbackSizes.TryGetValue(kind, out SizeEstimate existing))
            {
                ItemFallbackSizes[kind] = new SizeEstimate(Math.Min(existing.Min, est.Min), Math.Max(existing.Max, est.Max));
            }
            else
            {
                ItemFallbackSizes[kind] = est;
            }
        }

        private static bool TryGetUInt64Property(JsonElement obj, string propName, out ulong value)
        {
            if (obj.TryGetProperty(propName, out JsonElement elem) &&
                elem.ValueKind == JsonValueKind.Number &&
                elem.TryGetUInt64(out value))
            {
                return true;
            }

            value = 0;
            return false;
        }

        private CelType ResolveRef(string refStr, string costPath, string? fieldName)
        {
            if (_refCache.TryGetValue(refStr, out CelType? cached))
            {
                return cached;
            }

            if (!refStr.StartsWith("#/", StringComparison.Ordinal))
            {
                return CelType.Dyn;
            }

            JsonElement current = _root;
            string[] segments = refStr[2..].Split('/');
            foreach (string rawSegment in segments)
            {
                string segment = rawSegment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out JsonElement next))
                {
                    return CelType.Dyn;
                }

                current = next;
            }

            string refStructName = "$ref:" + refStr[2..];

            if (IsStructCandidate(current))
            {
                var placeholder = CelType.Struct(refStructName);
                _refCache[refStr] = placeholder;
                CompileSchema(current, refStructName, costPath, fieldName);
                return placeholder;
            }

            CelType resolved = CompileSchema(current, refStructName, costPath, fieldName);
            _refCache[refStr] = resolved;
            return resolved;
        }

        private static bool IsStructCandidate(JsonElement schema)
        {
            if (schema.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return schema.TryGetProperty("properties", out _) || schema.TryGetProperty("allOf", out _);
        }

        private CelType CompileTypedSchema(string jsonType, JsonElement schema, string path, string costPath, string? fieldName)
        {
            return jsonType switch
            {
                "string" => CompileStringSchema(schema, fieldName),
                "boolean" => CelType.Bool,
                "null" => CelType.Null,
                "integer" => _jsonOptions.NumberHandling == CelJsonNumberHandling.AlwaysDouble ? CelType.Double : CelType.Int,
                "number" => CelType.Double,
                "array" => CompileArray(schema, path, costPath),
                "object" => CompileObject(schema, path, costPath),
                _ => CelType.Dyn,
            };
        }

        private CelType CompileStringSchema(JsonElement schema, string? fieldName)
        {
            if (_schemaOptions.MapFormats &&
                schema.TryGetProperty("format", out JsonElement formatElem) &&
                formatElem.ValueKind == JsonValueKind.String)
            {
                string? fmt = formatElem.GetString();
                switch (fmt)
                {
                    case "date-time":
                        if (fieldName is not null)
                        {
                            FieldFormats[fieldName] = JsonStringFormat.DateTime;
                        }

                        return CelType.Timestamp;
                    case "duration":
                        if (fieldName is not null)
                        {
                            FieldFormats[fieldName] = JsonStringFormat.Duration;
                        }

                        return CelType.Duration;
                    case "byte":
                        if (fieldName is not null)
                        {
                            FieldFormats[fieldName] = JsonStringFormat.Byte;
                        }

                        return CelType.Bytes;
                }
            }

            return CelType.String;
        }

        private CelType CompileTypeArray(JsonElement typeArray, JsonElement schema, string path, string costPath, string? fieldName)
        {
            string? nonNullType = null;
            int nonNullCount = 0;

            foreach (JsonElement item in typeArray.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } t)
                {
                    if (!string.Equals(t, "null", StringComparison.Ordinal))
                    {
                        nonNullType = t;
                        nonNullCount++;
                    }
                }
            }

            if (nonNullCount == 1 && nonNullType is not null)
            {
                return CompileTypedSchema(nonNullType, schema, path, costPath, fieldName);
            }

            return nonNullCount == 0 ? CelType.Null : CelType.Dyn;
        }

        private CelType CompileArray(JsonElement schema, string path, string costPath)
        {
            if (schema.TryGetProperty("items", out JsonElement itemsElem) && itemsElem.ValueKind == JsonValueKind.Object)
            {
                string itemCostPath = string.IsNullOrEmpty(costPath) ? "[]" : costPath + "[]";
                CelType elemType = CompileSchema(itemsElem, path + "[]", itemCostPath, fieldName: null);
                return CelType.List(elemType);
            }

            return CelType.ListDyn;
        }

        private CelType CompileObject(JsonElement schema, string path, string costPath)
        {
            bool hasProperties = schema.TryGetProperty("properties", out JsonElement propsElem)
                && propsElem.ValueKind == JsonValueKind.Object;

            bool hasAdditionalProps = schema.TryGetProperty("additionalProperties", out JsonElement addPropsElem);
            bool hasPatternProps = schema.TryGetProperty("patternProperties", out JsonElement patternPropsElem)
                && patternPropsElem.ValueKind == JsonValueKind.Object;

            if (!hasProperties)
            {
                if (hasAdditionalProps && addPropsElem.ValueKind == JsonValueKind.Object)
                {
                    CelType valueType = CompileSchema(addPropsElem, path + ".*", costPath, fieldName: null);
                    return CelType.Map(CelType.String, valueType);
                }

                if (hasPatternProps)
                {
                    List<(Regex Pattern, CelType ValueType)> patterns = CompilePatternProperties(patternPropsElem, path, costPath);
                    CelType? common = null;
                    foreach ((_, CelType valueType) in patterns)
                    {
                        if (common is null)
                        {
                            common = valueType;
                        }
                        else if (!common.Equals(valueType))
                        {
                            common = CelType.Dyn;
                            break;
                        }
                    }

                    return CelType.Map(CelType.String, common ?? CelType.Dyn);
                }

                return CelType.Map(CelType.String, CelType.Dyn);
            }

            var structSchema = new StructSchema();
            Structs[path] = structSchema;

            foreach (JsonProperty prop in propsElem.EnumerateObject())
            {
                string childCostPath = string.IsNullOrEmpty(costPath) ? prop.Name : $"{costPath}.{prop.Name}";
                structSchema.Fields[prop.Name] = CompileSchema(prop.Value, $"{path}.{prop.Name}", childCostPath, prop.Name);
            }

            if (hasPatternProps)
            {
                structSchema.PatternProperties = CompilePatternProperties(patternPropsElem, path, costPath);
            }

            structSchema.AdditionalPropertiesType = ResolveAdditionalProperties(hasAdditionalProps, addPropsElem, path, costPath);

            return CelType.Struct(path);
        }

        private List<(Regex Pattern, CelType ValueType)> CompilePatternProperties(JsonElement patternPropsElem, string path, string costPath)
        {
            var result = new List<(Regex, CelType)>();
            foreach (JsonProperty prop in patternPropsElem.EnumerateObject())
            {
                CelType valueType = CompileSchema(prop.Value, $"{path}.pattern({prop.Name})", costPath, fieldName: null);
                Regex regex;
                try
                {
                    regex = new Regex(prop.Name, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
                }
                catch (NotSupportedException)
                {
                    regex = new Regex(prop.Name, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                }

                result.Add((regex, valueType));
            }

            return result;
        }

        private CelType? ResolveAdditionalProperties(bool hasAdditionalProps, JsonElement addPropsElem, string path, string costPath)
        {
            if (hasAdditionalProps)
            {
                return addPropsElem.ValueKind switch
                {
                    JsonValueKind.False => null,
                    JsonValueKind.True => CelType.Dyn,
                    JsonValueKind.Object => CompileSchema(addPropsElem, path + ".*", costPath, fieldName: null),
                    _ => null,
                };
            }

            return _schemaOptions.StrictObjectProperties ? null : CelType.Dyn;
        }

        private CelType CompileAllOf(JsonElement container, JsonElement allOfArray, string path, string costPath)
        {
            var merged = new StructSchema();
            Structs[path] = merged;

            if (container.TryGetProperty("properties", out JsonElement ownProps) && ownProps.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in ownProps.EnumerateObject())
                {
                    string childCostPath = string.IsNullOrEmpty(costPath) ? prop.Name : $"{costPath}.{prop.Name}";
                    merged.Fields[prop.Name] = CompileSchema(prop.Value, $"{path}.{prop.Name}", childCostPath, prop.Name);
                }
            }

            int idx = 0;
            foreach (JsonElement sub in allOfArray.EnumerateArray())
            {
                CelType subType = CompileSchema(sub, $"{path}&{idx++}", costPath, fieldName: null);
                if (subType.Kind == CelTypeKind.Struct && Structs.TryGetValue(subType.Name, out StructSchema? subStruct))
                {
                    foreach (KeyValuePair<string, CelType> kvp in subStruct.Fields)
                    {
                        merged.Fields[kvp.Key] = kvp.Value;
                    }

                    if (subStruct.AdditionalPropertiesType is not null)
                    {
                        merged.AdditionalPropertiesType = subStruct.AdditionalPropertiesType;
                    }
                }
            }

            return merged.Fields.Count > 0 ? CelType.Struct(path) : CelType.Dyn;
        }

        private CelType CompileUnion(JsonElement unionArray, string path, string costPath, string? fieldName)
        {
            CelType? nonNull = null;
            int nonNullCount = 0;
            int idx = 0;

            foreach (JsonElement sub in unionArray.EnumerateArray())
            {
                CelType t = CompileSchema(sub, $"{path}|{idx++}", costPath, fieldName);
                if (t.Kind != CelTypeKind.Null)
                {
                    nonNull = t;
                    nonNullCount++;
                }
            }

            return nonNullCount == 1 && nonNull is not null ? nonNull : CelType.Dyn;
        }

        private CelType InferFromLiteral(JsonElement literal) => literal.ValueKind switch
        {
            JsonValueKind.String => CelType.String,
            JsonValueKind.True or JsonValueKind.False => CelType.Bool,
            JsonValueKind.Null => CelType.Null,
            JsonValueKind.Number => _jsonOptions.NumberHandling != CelJsonNumberHandling.AlwaysDouble && literal.TryGetInt64(out _)
                ? CelType.Int
                : CelType.Double,
            _ => CelType.Dyn,
        };

        private CelType InferFromEnum(JsonElement enumArray)
        {
            CelType? common = null;
            foreach (JsonElement item in enumArray.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                CelType t = InferFromLiteral(item);
                if (common is null)
                {
                    common = t;
                }
                else if (!common.RuntimeEquals(t))
                {
                    return CelType.Dyn;
                }
            }

            return common ?? CelType.Dyn;
        }
    }
}
