using System.Text.Json;
using Celly.Interpreter;

namespace Celly.Json;

/// <summary>
/// Configuration options for asynchronous JSON streaming, filtering, and projection pipelines
/// in <see cref="CelJsonStreaming"/>. Instances are immutable and safe to share across threads.
/// </summary>
public sealed class CelJsonStreamOptions
{
    /// <summary>
    /// Default maximum line length (16 MiB) permitted when reading newline-delimited JSON (NDJSON)
    /// from a <see cref="System.IO.Pipelines.PipeReader"/> or <see cref="Stream"/>.
    /// </summary>
    public const int DefaultMaxLineBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Default approximate buffered byte threshold (16 KiB) used to trigger
    /// <see cref="System.IO.Pipelines.PipeWriter.FlushAsync"/> when <see cref="FlushPerRecord"/> is <see langword="false"/>.
    /// </summary>
    public const int DefaultFlushThresholdBytes = 16 * 1024;

    private readonly int _maxLineBytes = DefaultMaxLineBytes;
    private readonly int _flushThresholdBytes = DefaultFlushThresholdBytes;

    /// <summary>
    /// Shared default streaming options instance.
    /// </summary>
    public static CelJsonStreamOptions Default { get; } = new();

    /// <summary>
    /// Gets optional <see cref="CelJsonOptions"/> used when binding JSON elements for CEL filter evaluation
    /// (and shared with projection computed fields when <see cref="CelJsonProjectionOptions.JsonOptions"/> is <see langword="null"/>).
    /// </summary>
    public CelJsonOptions? JsonOptions { get; init; }

    /// <summary>
    /// Gets optional <see cref="EvalLimits"/> enforced when evaluating the CEL filter predicate.
    /// </summary>
    public EvalLimits? EvalLimits { get; init; }

    /// <summary>
    /// Gets an optional fallback <see cref="IActivation"/> consulted when a CEL variable is not present on the current JSON object.
    /// </summary>
    public IActivation? Fallback { get; init; }

    /// <summary>
    /// Gets options passed to <see cref="JsonDocument.Parse(System.Buffers.ReadOnlySequence{byte}, JsonDocumentOptions)"/>
    /// when parsing NDJSON lines.
    /// </summary>
    public JsonDocumentOptions DocumentOptions { get; init; }

    /// <summary>
    /// Gets options passed to <see cref="Utf8JsonWriter"/> when writing filtered or projected JSON output.
    /// Note that <see cref="JsonWriterOptions.Indented"/> must be <see langword="false"/> for NDJSON output.
    /// </summary>
    public JsonWriterOptions WriterOptions { get; init; }

    /// <summary>
    /// Gets the maximum allowed byte length for a single NDJSON line before throwing <see cref="InvalidDataException"/>.
    /// Defaults to <see cref="DefaultMaxLineBytes"/> (16 MiB). Must be greater than zero.
    /// </summary>
    public int MaxLineBytes
    {
        get => _maxLineBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0, nameof(MaxLineBytes));
            _maxLineBytes = value;
        }
    }

    /// <summary>
    /// Gets whether <see cref="System.IO.Pipelines.PipeWriter.FlushAsync"/> is invoked after every emitted record
    /// for low-latency streaming (e.g., HTTP chunked NDJSON or real-time event pipelines).
    /// Defaults to <see langword="true"/>. When <see langword="false"/>, flushes are batched until buffered bytes
    /// reach <see cref="FlushThresholdBytes"/> and once at the end of the stream.
    /// </summary>
    public bool FlushPerRecord { get; init; } = true;

    /// <summary>
    /// Gets the approximate buffered byte threshold at which <see cref="System.IO.Pipelines.PipeWriter.FlushAsync"/>
    /// is invoked when <see cref="FlushPerRecord"/> is <see langword="false"/>.
    /// Defaults to <see cref="DefaultFlushThresholdBytes"/> (16 KiB). Must be greater than zero.
    /// </summary>
    public int FlushThresholdBytes
    {
        get => _flushThresholdBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0, nameof(FlushThresholdBytes));
            _flushThresholdBytes = value;
        }
    }
}
