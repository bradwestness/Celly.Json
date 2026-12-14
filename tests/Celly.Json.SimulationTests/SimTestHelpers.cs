using System.IO.Pipelines;
using Faultline;

namespace Celly.Json.SimulationTests;

/// <summary>
/// Deterministic <see cref="PipeScheduler"/> that routes continuations back through the active
/// <see cref="SynchronizationContext"/> (Faultline's single-threaded scheduler) instead of the OS thread pool.
/// </summary>
internal sealed class SimPipeScheduler : PipeScheduler
{
    public static SimPipeScheduler Instance { get; } = new();

    public static Pipe CreatePipe(long pauseWriterThreshold = 0, long resumeWriterThreshold = 0)
        => new(new PipeOptions(
            readerScheduler: Instance,
            writerScheduler: Instance,
            pauseWriterThreshold: pauseWriterThreshold,
            resumeWriterThreshold: resumeWriterThreshold,
            useSynchronizationContext: true));

    private sealed record PipeWorkItem(Action<object?> Callback, object? State);

    public override void Schedule(Action<object?> action, object? state)
    {
        SynchronizationContext? ctx = SynchronizationContext.Current;
        if (ctx is not null)
        {
            ctx.Post(
                static payload =>
                {
                    if (payload is PipeWorkItem item)
                    {
                        item.Callback(item.State);
                    }
                },
                new PipeWorkItem(action, state));
        }
        else
        {
            action(state);
        }
    }
}

/// <summary>
/// Simulated chunked seekable <see cref="Stream"/> that yields to <see cref="SimWorld"/> on every async
/// read/write so Faultline cancellation and exception sweeps exercise every I/O await boundary.
/// </summary>
internal sealed class SimChunkedStream : Stream
{
    private readonly SimWorld _sim;
    private readonly MemoryStream _inner;
    private readonly int _chunkSize;
    private bool _disposed;

    public SimChunkedStream(SimWorld sim, byte[]? initialData = null, int chunkSize = 19)
    {
        _sim = sim;
        _inner = initialData is null ? new MemoryStream() : new MemoryStream(initialData, writable: false);
        _chunkSize = chunkSize;
    }

    public bool IsDisposed => _disposed;

    public byte[] ToArray() => _inner.ToArray();

    public override bool CanRead => !_disposed && _inner.CanRead;

    public override bool CanSeek => !_disposed && _inner.CanSeek;

    public override bool CanWrite => !_disposed && _inner.CanWrite;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() => _inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken)
        => _sim.DelayAsync(TimeSpan.FromMilliseconds(1), cancellationToken);

    public override int Read(byte[] buffer, int offset, int count)
        => _inner.Read(buffer, offset, Math.Min(count, _chunkSize));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _sim.DelayAsync(TimeSpan.FromMilliseconds(1), cancellationToken);
        int toRead = Math.Min(buffer.Length, _chunkSize);
        return await _inner.ReadAsync(buffer[..toRead], cancellationToken);
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await _sim.DelayAsync(TimeSpan.FromMilliseconds(1), cancellationToken);
        int toRead = Math.Min(count, _chunkSize);
        return await _inner.ReadAsync(buffer.AsMemory(offset, toRead), cancellationToken);
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _sim.DelayAsync(TimeSpan.FromMilliseconds(1), cancellationToken);
        await _inner.WriteAsync(buffer, cancellationToken);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await _sim.DelayAsync(TimeSpan.FromMilliseconds(1), cancellationToken);
        await _inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
