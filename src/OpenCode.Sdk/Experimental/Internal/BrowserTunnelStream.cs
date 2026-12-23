namespace OpenCode.Sdk.Internal;

/// <summary>
/// One network connection that the server opened, as a stream. Reading returns 0 once the other side has sent
/// everything; <see cref="CompleteWritesAsync"/> tells the other side the same. It is asynchronous only.
/// </summary>
internal sealed class BrowserTunnelStream : Stream
{
    private readonly BrowserTunnelChannel _channel;
    private bool _disposed;

    public BrowserTunnelStream(BrowserTunnelChannel channel) => _channel = channel;

    public override bool CanRead => !_disposed;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Says that no more bytes will be written. Reading goes on.</summary>
    /// <param name="cancellationToken">Ends only the waiting; the end of the writes is still sent.</param>
    /// <returns>A task that ends when the end of the writes is on its way behind every written byte.</returns>
    public Task CompleteWritesAsync(CancellationToken cancellationToken = default) => _channel.CompleteWritesAsync(cancellationToken);

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override int Read(byte[] buffer, int offset, int count) => throw AsynchronousOnly(nameof(ReadAsync));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _channel.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

#if NET
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _channel.ReadAsync(buffer, cancellationToken);
#endif

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw AsynchronousOnly(nameof(WriteAsync));

    /// <remarks>Ends when the bytes are on their way. It waits while the other side takes no more, so a slow reader slows the writer down.</remarks>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _channel.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

#if NET
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _channel.WriteAsync(buffer, cancellationToken);
#endif

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _channel.Abandon(new ObjectDisposedException(nameof(BrowserTunnelStream)));
        }

        base.Dispose(disposing);
    }

    private static NotSupportedException AsynchronousOnly(string method) =>
        new($"A browser tunnel stream is asynchronous only. Use {method}.");
}
