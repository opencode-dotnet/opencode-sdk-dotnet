using System.Diagnostics;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// One stream inside the tunnel: what the server may still send, what it may still receive, and which half has
/// ended. Members that say so run under <see cref="BrowserTunnelMultiplexer.Gate"/>.
/// </summary>
internal sealed class BrowserTunnelChannel(BrowserTunnelMultiplexer tunnel, uint id) : IBrowserTunnelChannel
{
    private readonly Queue<ArraySegment<byte>> _inbound = new();
    private readonly TaskCompletionSource<bool> _finished = NewSignal();
    private readonly TaskCompletionSource<bool> _opened = NewSignal();
    private TaskCompletionSource<bool>? _arrival;
    private TaskCompletionSource<bool>? _written;
    private Exception? _failure;
    private ReadOnlyMemory<byte> _outbound;
    private int _headOffset;
    private int _receiveWindow = BrowserTunnelLimits.ReceiveWindow;
    private int _sendWindow;
    private int _taken;
    private bool _finishing;
    private bool _finishSent;
    private bool _serverFinished;

    public uint Id { get; } = id;

    public bool IsOpen { get; private set; }

    /// <summary>Gets or sets whether the channel waits for its turn to send.</summary>
    public bool IsScheduled { get; set; }

    /// <summary>Gets whether a turn would send something now. The caller holds the gate.</summary>
    public bool HasOutput => IsOpen && _failure is null && (_outbound.IsEmpty ? _finishing && !_finishSent : _sendWindow > 0);

    public async Task WaitUntilOpenAsync(CancellationToken cancellationToken)
    {
        var opened = _opened.Task;
        try
        {
            if (await opened.WaitAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (OperationCanceledException exception)
        {
            Abandon(exception);
            throw;
        }

        // Only Close answers false, and it sets the failure first.
        throw new OpenCodeTransportException(_failure!.Message, _failure);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            Task arrival;
            lock (tunnel.Gate)
            {
                if (_inbound.Count > 0)
                {
                    return Take(buffer.Span);
                }

                ThrowIfClosed();
                if (_serverFinished)
                {
                    return 0;
                }

                _arrival ??= NewSignal();
                arrival = _arrival.Task;
            }

            await arrival.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Ends once every byte is in a frame, so the caller's buffer needs no copy of its own while it waits for credit.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource<bool> written;
        lock (tunnel.Gate)
        {
            ThrowIfClosed();
            ThrowIfWriting();
            if (_finishing)
            {
                throw new InvalidOperationException("The writes of this browser tunnel stream are complete.");
            }

            if (buffer.IsEmpty)
            {
                return;
            }

            _outbound = buffer;
            _written = written = NewSignal();
            tunnel.Schedule(this);
        }

        try
        {
            if (await written.Task.WaitAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // The caller gets its buffer back, so no later turn may read from it.
            lock (tunnel.Gate)
            {
                _outbound = default;
            }

            throw;
        }

        ThrowIfClosed();
    }

    public async Task CompleteWritesAsync(CancellationToken cancellationToken)
    {
        var finished = _finished.Task;
        lock (tunnel.Gate)
        {
            if (!_finishSent)
            {
                ThrowIfClosed();
                ThrowIfWriting();
                _finishing = true;
                tunnel.Schedule(this);
            }
        }

        if (!await finished.WaitAsync(cancellationToken).ConfigureAwait(false))
        {
            ThrowIfClosed();
        }
    }

    /// <summary>Gives the stream up. The server is told to cancel it unless both halves have ended.</summary>
    /// <param name="reason">What later calls on the stream report.</param>
    public void Abandon(Exception reason)
    {
        lock (tunnel.Gate)
        {
            Close(reason, BrowserTunnelResetCode.Cancelled);
        }
    }

    /// <summary>Takes one frame from the server. The caller holds the gate.</summary>
    public void Accept(BrowserTunnelFrame frame)
    {
        switch (frame.Type)
        {
            case BrowserTunnelFrameType.Opened when !IsOpen:
                IsOpen = true;
                _sendWindow = frame.Window;
                _ = _opened.TrySetResult(true);
                break;
            case BrowserTunnelFrameType.Data when IsOpen:
                Receive(frame.Data);
                break;
            case BrowserTunnelFrameType.Data:
                tunnel.Drop(frame.Data);
                break;
            case BrowserTunnelFrameType.WindowUpdate when IsOpen && _sendWindow + frame.Window > BrowserTunnelLimits.MaxWindow:
                Refuse("Server sent overflowing WINDOW_UPDATE.", BrowserTunnelResetCode.ProtocolError);
                break;
            case BrowserTunnelFrameType.WindowUpdate when IsOpen:
                _sendWindow += frame.Window;
                tunnel.Schedule(this);
                break;
            case BrowserTunnelFrameType.Finish when IsOpen:
                _serverFinished = true;
                Announce();
                RemoveWhenDone();
                break;
            case BrowserTunnelFrameType.Reset:
                Close(new OpenCodeTransportException($"The opencode server ended the browser tunnel stream: {frame.Reason}"));
                break;
            default:
                break;
        }
    }

    /// <summary>Puts the next bytes, or the end of the writes, into a frame. The caller holds the gate.</summary>
    public ArraySegment<byte> TakeFrame()
    {
        Debug.Assert(HasOutput, "Only a channel with output gets a turn.");
        if (_outbound.IsEmpty)
        {
            _finishSent = true;
            _ = _finished.TrySetResult(true);
            RemoveWhenDone();
            return tunnel.Encoder.Finish(Id);
        }

        var count = Math.Min(Math.Min(_outbound.Length, BrowserTunnelLimits.DataChunk), _sendWindow);
        var frame = tunnel.Encoder.Data(Id, _outbound.Span[..count]);
        _outbound = _outbound[count..];
        _sendWindow -= count;
        if (_outbound.IsEmpty)
        {
            _ = _written!.TrySetResult(true);
        }

        return frame;
    }

    /// <summary>Ends the stream with a failure and wakes everyone who waits on it. The caller holds the gate.</summary>
    public void Close(Exception failure, BrowserTunnelResetCode? reset = null)
    {
        if (_failure is not null)
        {
            return;
        }

        _failure = failure;
        if (tunnel.Remove(this) && reset is { } code)
        {
            tunnel.Send(tunnel.Encoder.Reset(Id, code));
        }

        while (_inbound.Count > 0)
        {
            tunnel.Release(_inbound.Dequeue());
        }

        _outbound = default;
        _ = _opened.TrySetResult(false);
        _ = _written?.TrySetResult(false);
        _ = _finished.TrySetResult(false);
        Announce();
    }

    private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Receive(ArraySegment<byte> data)
    {
        if (_serverFinished || data.Count > _receiveWindow)
        {
            tunnel.Drop(data);
            Refuse(_serverFinished ? "Server sent DATA after FIN." : "Server exceeded stream receive window.", BrowserTunnelResetCode.ProtocolError);
        }
        else if (!tunnel.TryBuffer(data))
        {
            tunnel.Drop(data);
            Refuse("Attachment receive buffer exceeded.", BrowserTunnelResetCode.LimitExceeded);
        }
        else
        {
            _receiveWindow -= data.Count;
            _inbound.Enqueue(data);
            Announce();
        }
    }

    private int Take(Span<byte> buffer)
    {
        var head = _inbound.Peek();
        var count = Math.Min(buffer.Length, head.Count - _headOffset);
        head.AsSpan(_headOffset, count).CopyTo(buffer);
        _headOffset += count;
        if (_headOffset == head.Count)
        {
            tunnel.Release(_inbound.Dequeue());
            _headOffset = 0;
        }

        _taken += count;
        if (!_serverFinished && _taken >= BrowserTunnelLimits.CreditBatch)
        {
            _receiveWindow += _taken;
            tunnel.Send(tunnel.Encoder.WindowUpdate(Id, _taken));
            _taken = 0;
        }

        RemoveWhenDone();
        return count;
    }

    private void Announce()
    {
        _ = _arrival?.TrySetResult(true);
        _arrival = null;
    }

    private void Refuse(string reason, BrowserTunnelResetCode code) =>
        Close(new OpenCodeTransportException($"The opencode browser tunnel stream was refused: {reason}"), code);

    private void RemoveWhenDone()
    {
        if (_serverFinished && _inbound.Count is 0 && _finishSent)
        {
            _ = tunnel.Remove(this);
        }
    }

    private void ThrowIfWriting()
    {
        if (!_outbound.IsEmpty)
        {
            throw new InvalidOperationException("Another write on this browser tunnel stream is still in progress.");
        }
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
