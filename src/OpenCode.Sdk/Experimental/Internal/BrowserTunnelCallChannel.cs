namespace OpenCode.Sdk.Internal;

/// <summary>One connection of the older way. The server allows one read and one write at a time.</summary>
internal sealed class BrowserTunnelCallChannel(BrowserTunnelRpc rpc, string id, Action<BrowserTunnelCallChannel> forget) : IBrowserTunnelChannel, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _closing;
    private Exception? _failure;
    private ReadOnlyMemory<byte> _unread;
    private Task<BrowserTunnelRead?>? _reading;
    private Task<Exception?> _writing = Task.FromResult<Exception?>(null);
    private bool _ended;
    private bool _finished;
    private int _readers;
    private int _writers;

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Enter(ref _readers, "read");
        try
        {
            while (_unread.IsEmpty && !_ended)
            {
                Task<BrowserTunnelRead?> reading;
                lock (_gate)
                {
                    ThrowIfClosed();
                    // A canceled caller leaves the call running: its bytes have left the server and belong to the next read.
                    reading = _reading ??= rpc.ReadAsync(id, _lifetime.Token);
                }

                var read = await reading.WaitAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new OpenCodeTransportException("The opencode server answered a read of the browser tunnel with nothing.");
                if (read.Eof)
                {
                    // The server also ends a connection whose write broke off, so the end is true only once the write is back.
                    Task<Exception?> writing;
                    lock (_gate)
                    {
                        writing = _writing;
                    }

                    _ = await writing.WaitAsync(cancellationToken).ConfigureAwait(false);

                    // The server also ends it when another browser takes over, and no longer knows this one then. It refuses even an ID
                    // that no connection has (its own are UUIDs), while a browser that is still attached gets an answer.
                    await rpc.CloseAsync("none", cancellationToken).ConfigureAwait(false);
                }

                _reading = null;
                _unread = read.Data;
                _ended = read.Eof;
            }

            ThrowIfClosed();
            var count = Math.Min(buffer.Length, _unread.Length);
            _unread[..count].CopyTo(buffer);
            _unread = _unread[count..];
            return count;
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            throw FailureClassification.CallerCancellation(exception, exception.Message, cancellationToken);
        }
        catch (Exception exception) when (exception is OpenCodeException or OperationCanceledException)
        {
            throw Broken(exception);
        }
        finally
        {
            Volatile.Write(ref _readers, 0);
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Enter(ref _writers, "write");
        try
        {
            if (_finished)
            {
                throw new InvalidOperationException("The writes of this browser tunnel stream are complete.");
            }

            for (; !buffer.IsEmpty; buffer = buffer[Math.Min(buffer.Length, BrowserTunnelLimits.CallChunk)..])
            {
                await SendAsync(buffer[..Math.Min(buffer.Length, BrowserTunnelLimits.CallChunk)], end: false, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref _writers, 0);
        }
    }

    public async Task CompleteWritesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Enter(ref _writers, "write");
        try
        {
            if (!_finished)
            {
                await SendAsync(ReadOnlyMemory<byte>.Empty, end: true, cancellationToken).ConfigureAwait(false);
                _finished = true;
            }
        }
        finally
        {
            Volatile.Write(ref _writers, 0);
        }
    }

    public void Abandon(Exception reason) => _ = CloseAsync(reason);

    public ValueTask DisposeAsync() => new(CloseAsync(new ObjectDisposedException(nameof(BrowserTunnelStream))));

    /// <summary>Ends what still runs and frees the server's slot. Whoever comes second waits for the same end.</summary>
    public async Task CloseAsync(Exception reason)
    {
        Task closing;
        lock (_gate)
        {
            _failure ??= reason;
            closing = _closing ??= CloseCoreAsync();
        }

        await closing.ConfigureAwait(false);
    }

    private async Task CloseCoreAsync()
    {
        await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);

        // Best effort, as upstream. A canceled caller can have left the read behind.
        var calls = Task.WhenAll(rpc.CloseAsync(id, CancellationToken.None), _reading ?? Task.CompletedTask, _writing);
        _ = await Task.WhenAny(calls).ConfigureAwait(false);
        _ = calls.Exception;
        _lifetime.Dispose();
        forget(this);
    }

    private async Task SendAsync(ReadOnlyMemory<byte> data, bool end, CancellationToken cancellationToken)
    {
        Task<Exception?> writing;
        lock (_gate)
        {
            ThrowIfClosed();
            writing = _writing = WriteCallAsync(data, end, cancellationToken);
        }

        if (await writing.ConfigureAwait(false) is { } failure)
        {
            throw cancellationToken.IsCancellationRequested && failure is OperationCanceledException
                ? FailureClassification.CallerCancellation(failure, failure.Message, cancellationToken) : Broken(failure);
        }
    }

    /// <summary>Returns the failure of the call. One without the server's answer has ended the stream by then.</summary>
    private async Task<Exception?> WriteCallAsync(ReadOnlyMemory<byte> data, bool end, CancellationToken cancellationToken)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await rpc.WriteAsync(id, data, end, either.Token).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is OpenCodeException or OperationCanceledException)
        {
            if (exception is not OpenCodeRpcException)
            {
                Abandon(new OpenCodeTransportException("A write that was not answered ended this browser tunnel stream.", exception));
            }

            return exception;
        }
    }

    private static void Enter(ref int users, string what)
    {
        if (Interlocked.Exchange(ref users, 1) is 1)
        {
            throw new InvalidOperationException($"Another {what} on this browser tunnel stream is still in progress.");
        }
    }

    private IOException Broken(Exception exception)
    {
        ThrowIfClosed();
        return new IOException(exception.Message, exception);
    }

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_failure is ObjectDisposedException, typeof(BrowserTunnelStream));
        if (_failure is not null)
        {
            throw new IOException(_failure.Message, _failure);
        }
    }
}
