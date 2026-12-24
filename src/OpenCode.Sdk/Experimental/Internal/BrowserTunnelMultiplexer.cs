using System.Buffers;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Many byte streams over one WebSocket, as upstream's <c>createClientMux</c>. One loop reads frames and one
/// writes them: control frames first, then one data frame per stream in turn, so a large transfer never holds
/// up a small one. <see cref="Gate"/> guards the state of the tunnel and of every channel.
/// </summary>
internal sealed class BrowserTunnelMultiplexer : IAsyncDisposable
{
    private readonly Dictionary<uint, BrowserTunnelChannel> _channels = [];
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<ArraySegment<byte>> _control = new();
    private readonly ArrayPool<byte> _pool;
    private readonly Task _run;
    private readonly TimeProvider _time;
    private readonly Queue<BrowserTunnelChannel> _turns = new();
    private readonly Channel<bool> _work = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private int _buffered;
    private bool _disposed;
    private OpenCodeTransportException? _failure;
    private ArraySegment<byte>? _goAway;
    private long _lastHeard;
    private uint _lastStreamId;

    public BrowserTunnelMultiplexer(ITerminalWebSocket socket, TimeProvider time, ArrayPool<byte>? pool = null)
    {
        _time = time;
        _pool = pool ?? ArrayPool<byte>.Shared;
        Encoder = new BrowserTunnelFrameEncoder(_pool);
        _lastHeard = time.GetTimestamp();
        Completion = _completion.Task;
        // The heartbeat finds a server that no longer takes anything, so a send needs no time limit of its own.
        var core = new TerminalSocketCore<BrowserTunnelFrame>(socket, new BrowserTunnelFrameDecoder(_pool), new BrowserTunnelClosePolicy(),
            typeof(BrowserTunnelMultiplexer), time, _pool, label: "browser tunnel")
        { SendTimeout = Timeout.InfiniteTimeSpan };
        _run = RunAsync(core);
    }

    /// <summary>Gets a task that ends well only through <see cref="DisposeAsync"/>, and otherwise fails with the reason.</summary>
    public Task Completion { get; }

    public BrowserTunnelFrameEncoder Encoder { get; }

    public Lock Gate { get; } = new();

    private bool HasEnded => _disposed || _failure is not null;

    /// <summary>Opens a stream to a host and port as the server sees them, once the server is connected to it.</summary>
    public async Task<BrowserTunnelStream> OpenStreamAsync(string host, int port, CancellationToken cancellationToken)
    {
        // The server ends the whole tunnel over an address that it cannot read, so a wrong one stays here.
        if (host.Length is 0 or > BrowserTunnelLimits.MaxHostLength || !host.All(IsHostCharacter))
        {
            throw new ArgumentException($"'{host}' is not a host name or an IP address in ASCII.", nameof(host));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        cancellationToken.ThrowIfCancellationRequested();
        BrowserTunnelChannel channel;
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(BrowserTunnelConnection));
            if (_failure is not null)
            {
                throw new OpenCodeTransportException(_failure.Message, _failure);
            }

            if (_channels.Count >= BrowserTunnelLimits.MaxStreams ||
                _channels.Values.Count(static channel => !channel.IsOpen) >= BrowserTunnelLimits.MaxOpening)
            {
                throw new OpenCodeTransportException(
                    $"The opencode browser tunnel carries at most {BrowserTunnelLimits.MaxStreams} streams, {BrowserTunnelLimits.MaxOpening} of them opening.");
            }

            channel = new BrowserTunnelChannel(this, ++_lastStreamId);
            _channels.Add(channel.Id, channel);
            Send(Encoder.Open(channel.Id, host, port));
        }

        await channel.WaitUntilOpenAsync(cancellationToken).ConfigureAwait(false);
        return new BrowserTunnelChannelStream(channel);
    }

    /// <summary>Ends every stream, tells the server that the client leaves, and closes the socket.</summary>
    public ValueTask DisposeAsync()
    {
        End(failure: null, BrowserTunnelResetCode.Cancelled, "client closed");
        return new ValueTask(_run);
    }

    /// <summary>Queues a control frame. The caller holds <see cref="Gate"/>.</summary>
    public void Send(ArraySegment<byte> frame)
    {
        _control.Enqueue(frame);
        _ = _work.Writer.TryWrite(true);
    }

    /// <summary>Gives a channel its next turn if it has something to send. The caller holds <see cref="Gate"/>.</summary>
    public void Schedule(BrowserTunnelChannel channel)
    {
        if (!channel.IsScheduled && channel.HasOutput)
        {
            channel.IsScheduled = true;
            _turns.Enqueue(channel);
            _ = _work.Writer.TryWrite(true);
        }
    }

    /// <summary>Takes room for unread bytes, or refuses. The caller holds <see cref="Gate"/>.</summary>
    public bool TryBuffer(ArraySegment<byte> data)
    {
        if (_buffered + data.Count > BrowserTunnelLimits.MaxBuffered)
        {
            return false;
        }

        _buffered += data.Count;
        return true;
    }

    /// <summary>Gives back the room and the array of buffered bytes. The caller holds <see cref="Gate"/>.</summary>
    public void Release(ArraySegment<byte> data)
    {
        _buffered -= data.Count;
        Drop(data);
    }

    /// <summary>Gives back the array of a frame that nobody takes.</summary>
    public void Drop(ArraySegment<byte> data) => _pool.Return(data.Array!);

    /// <summary>Forgets a channel. The caller holds <see cref="Gate"/>.</summary>
    /// <returns>Whether the server still knows the stream.</returns>
    public bool Remove(BrowserTunnelChannel channel) => _channels.Remove(channel.Id) && !HasEnded;

    private static bool IsHostCharacter(char character) =>
        character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or ':' or '%' or '-';

    private async Task RunAsync(TerminalSocketCore<BrowserTunnelFrame> core)
    {
        Task loops;
        var heartbeat = _time.CreateTimer(_ => Beat(), null, BrowserTunnelLimits.HeartbeatInterval, BrowserTunnelLimits.HeartbeatInterval);
        await using (core.ConfigureAwait(false))
        await using (heartbeat.ConfigureAwait(false))
        {
            loops = Task.WhenAll(ReceiveFramesAsync(core), SendFramesAsync(core));
            var ended = _completion.Task;
            _ = await Task.WhenAny(ended).ConfigureAwait(false);

            if (_goAway is { } frame)
            {
                // The core's disposal cancels a send that waits for its turn, so the goodbye goes first. Best effort, as
                // upstream: behind a stuck send it gives up, and the close follows in any case.
                using var limit = TimedCancellation.Create(BrowserTunnelLimits.GoodbyeTimeout, _time);
                var goodbye = SendFrameAsync(core, frame, limit.Token);
                _ = await Task.WhenAny(goodbye).ConfigureAwait(false);
                _ = goodbye.Exception;
            }
        }

        await loops.ConfigureAwait(false);
    }

    private async Task ReceiveFramesAsync(TerminalSocketCore<BrowserTunnelFrame> core)
    {
        try
        {
            await foreach (var frame in core.ReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                Accept(frame);
            }
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private async Task SendFramesAsync(TerminalSocketCore<BrowserTunnelFrame> core)
    {
        try
        {
            while (await _work.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                _ = _work.Reader.TryRead(out _);
                while (TryTakeFrame(out var frame))
                {
                    await SendFrameAsync(core, frame, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private static Task SendFrameAsync(TerminalSocketCore<BrowserTunnelFrame> core, ArraySegment<byte> frame, CancellationToken cancellationToken) =>
        core.SendAsync(static frame => frame, frame, WebSocketMessageType.Binary, TerminalSendActions.Rented, cancellationToken);

    private bool TryTakeFrame(out ArraySegment<byte> frame)
    {
        lock (Gate)
        {
            if (_control.TryDequeue(out frame))
            {
                return true;
            }

            while (_turns.TryDequeue(out var channel))
            {
                channel.IsScheduled = false;
                if (channel.HasOutput)
                {
                    frame = channel.TakeFrame();
                    Schedule(channel);
                    return true;
                }
            }

            return false;
        }
    }

    private void Accept(BrowserTunnelFrame frame)
    {
        switch (frame.Type)
        {
            case BrowserTunnelFrameType.Malformed:
                End(new OpenCodeTransportException($"The opencode browser tunnel broke its protocol: {frame.Reason}"),
                    BrowserTunnelResetCode.ProtocolError, frame.Reason);
                return;
            case BrowserTunnelFrameType.GoAway:
                End(new OpenCodeTransportException($"The opencode server ended the browser tunnel: {frame.Reason}"));
                return;
            default:
                break;
        }

        lock (Gate)
        {
            _lastHeard = _time.GetTimestamp();
            if (frame.Type is BrowserTunnelFrameType.Ping && !HasEnded)
            {
                Send(Encoder.Heartbeat(BrowserTunnelFrameType.Pong, frame.Token));
            }
            else if (_channels.TryGetValue(frame.StreamId, out var channel))
            {
                channel.Accept(frame);
            }
            else if (frame.Type is BrowserTunnelFrameType.Data)
            {
                Drop(frame.Data);
            }
        }
    }

    private void Beat()
    {
        lock (Gate)
        {
            if (HasEnded)
            {
                return;
            }

            if (_time.GetElapsedTime(_lastHeard) <= BrowserTunnelLimits.HeartbeatTimeout)
            {
                // The server only sends the token back, and nothing here matches it to its ping.
                Send(Encoder.Heartbeat(BrowserTunnelFrameType.Ping, token: 0));
                return;
            }
        }

        End(new OpenCodeTransportException("The opencode browser tunnel heartbeat timed out."));
    }

    private void Fail(Exception exception) =>
        End(exception as OpenCodeTransportException ?? new OpenCodeTransportException("The opencode browser tunnel failed.", exception));

    private void End(OpenCodeTransportException? failure, BrowserTunnelResetCode? goAway = null, string reason = "")
    {
        lock (Gate)
        {
            var ended = HasEnded;
            _disposed |= failure is null;
            if (ended)
            {
                return;
            }

            _failure = failure;
            if (goAway is { } code)
            {
                _goAway = Encoder.GoAway(code, reason);
            }

            foreach (var channel in _channels.Values.ToArray())
            {
                channel.Close(failure ?? new OpenCodeTransportException("The opencode browser tunnel was disposed."));
            }

            while (_control.TryDequeue(out var frame))
            {
                Drop(frame);
            }

            _turns.Clear();
            _ = _work.Writer.TryComplete();
        }

        if (failure is null)
        {
            _ = _completion.TrySetResult(true);
        }
        else
        {
            _ = _completion.TrySetException(failure);
            _ = _completion.Task.Exception;
        }
    }
}
