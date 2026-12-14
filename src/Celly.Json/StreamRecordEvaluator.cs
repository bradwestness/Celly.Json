using System.Buffers;
using System.Text.Json;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json;

/// <summary>
/// Reusable per-stream record evaluator and projector that keeps a single <see cref="JsonElementActivation"/>
/// (and pre-compiled <see cref="CelJsonProjectionPlan"/>) alive across every element in an async pipeline.
/// </summary>
internal sealed class StreamRecordEvaluator
{
    private readonly CelProgram? _predicate;
    private readonly CelJsonProjectionPlan? _projectionPlan;
    private readonly CelJsonOptions _filterJsonOptions;
    private readonly CelJsonOptions _projectionJsonOptions;
    private readonly EvalLimits? _evalLimits;
    private readonly IActivation? _fallback;
    private readonly bool _shareActivation;

    private JsonElementActivation? _filterActivation;
    private JsonElementActivation? _projectionActivation;

    public StreamRecordEvaluator(
        CelProgram? predicate,
        CelJsonProjectionOptions? projection,
        CelJsonStreamOptions options)
    {
        _predicate = predicate;
        _projectionPlan = projection is null ? null : new CelJsonProjectionPlan(projection);
        _filterJsonOptions = options.JsonOptions ?? CelJsonOptions.Default;
        _projectionJsonOptions = projection?.JsonOptions ?? _filterJsonOptions;
        _evalLimits = options.EvalLimits;
        _fallback = options.Fallback;
        _shareActivation = predicate is not null && ReferenceEquals(_filterJsonOptions, _projectionJsonOptions);
    }

    public bool Matches(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (_predicate is null)
        {
            return true;
        }

        if (_filterActivation is null)
        {
            _filterActivation = new JsonElementActivation(element, _filterJsonOptions, _fallback);
        }
        else
        {
            _filterActivation.Reset(element);
        }

        CelValue result = _evalLimits is null
            ? _predicate.Eval(_filterActivation)
            : _predicate.Eval(_filterActivation, _evalLimits);

        return result.AsBool();
    }

    public void WriteRecord(Utf8JsonWriter writer, JsonElement element)
    {
        if (_projectionPlan is null)
        {
            element.WriteTo(writer);
            return;
        }

        JsonElementActivation? activation = null;
        if (_projectionPlan.HasComputedFields)
        {
            if (_shareActivation && _filterActivation is not null)
            {
                activation = _filterActivation;
            }
            else if (_projectionActivation is null)
            {
                _projectionActivation = new JsonElementActivation(element, _projectionJsonOptions, _fallback);
                activation = _projectionActivation;
            }
            else
            {
                _projectionActivation.Reset(element);
                activation = _projectionActivation;
            }
        }

        _projectionPlan.WriteObject(writer, element, activation);
    }

    public JsonElement ProjectDetached(
        JsonElement element,
        ArrayBufferWriter<byte> buffer,
        Utf8JsonWriter writer,
        JsonDocumentOptions documentOptions)
    {
        buffer.ResetWrittenCount();
        writer.Reset(buffer);
        WriteRecord(writer, element);
        writer.Flush();

        using JsonDocument doc = JsonDocument.Parse(buffer.WrittenMemory, documentOptions);
        return doc.RootElement.Clone();
    }
}
