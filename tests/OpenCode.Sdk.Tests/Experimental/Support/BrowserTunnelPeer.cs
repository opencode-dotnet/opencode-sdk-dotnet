using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental.Support;

/// <summary>The server's side of a tunnel in memory: the socket that the client gets, and what a test does as the server.</summary>
internal sealed class BrowserTunnelPeer : ITerminalWebSocket
{
    private readonly Channel<BrowserTunnelMessage> _received = Channel.CreateUnbounded<BrowserTunnelMessage>();
    private readonly Channel<byte[]> _sent = Channel.CreateUnbounded<byte[]>();
    private byte[] _current = [];
    private int _offset;
    private Channel<bool>? _sendGate;

    public WebSocketCloseStatus? CloseStatus { get; private set; }

    public string? CloseStatusDescription { get; private set; }

    public bool IsClosed { get; private set; }

    public bool IsDisposed { get; private set; }

    /// <summary>Takes the client's next message.</summary>
    public Task<BrowserTunnelMessage> NextAsync() => _received.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard.Bound);

    public async Task<BrowserTunnelMessage> NextAsync(byte type)
    {
        var message = await NextAsync();
        await Assert.That(message.Type).IsEqualTo(type);
        return message;
    }

    /// <summary>Admits the stream that the client asks for next.</summary>
    public async Task<uint> AdmitAsync(int window)
    {
        var open = await NextAsync(BrowserTunnelMessage.Open);
        Send(BrowserTunnelMessage.Opened, open.StreamId, window);
        return open.StreamId;
    }

    public void Send(byte type, uint streamId, byte[] payload) => Send(new BrowserTunnelMessage(type, streamId, payload).ToBytes());

    public void Send(byte type, uint streamId, int number)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(payload, number);
        Send(type, streamId, payload);
    }

    public void Send(byte type, uint streamId, ushort code, string reason) =>
        Send(type, streamId, [(byte)(code >> 8), (byte)code, .. Encoding.UTF8.GetBytes(reason)]);

    public void Send(byte[] message) => _ = _sent.Writer.TryWrite(message);

    public void Close(int status, string reason)
    {
        CloseStatus = (WebSocketCloseStatus)status;
        CloseStatusDescription = reason;
        Send([]);
    }

    /// <summary>Sends as a server does once the client has asked: in chunks, never more than the credit allows. Returns the credits.</summary>
    public async Task<IReadOnlyList<int>> ServeAsync(byte[] data, int window)
    {
        const int chunk = 16 * 1024;
        var credits = new List<int>();
        var asked = await NextAsync(BrowserTunnelMessage.Finish);
        for (var sent = 0; sent < data.Length; sent += chunk)
        {
            while (window < chunk)
            {
                credits.Add((await NextAsync(BrowserTunnelMessage.WindowUpdate)).Number);
                window += credits[^1];
            }

            Send(BrowserTunnelMessage.Data, asked.StreamId, [.. data.Skip(sent).Take(chunk)]);
            window -= chunk;
        }

        Send(BrowserTunnelMessage.Finish, asked.StreamId, []);
        return credits;
    }

    /// <summary>Keeps the client's next message inside the socket until <see cref="ReleaseSends"/>.</summary>
    public void HoldSends() => _sendGate = Channel.CreateUnbounded<bool>();

    public void ReleaseSends() => _sendGate?.Writer.TryComplete();

    public async Task<PtyReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        if (_offset == _current.Length)
        {
            ObjectDisposedException.ThrowIf(!await _sent.Reader.WaitToReadAsync(cancellationToken), this);
            _ = _sent.Reader.TryRead(out _current!);
            _offset = 0;
            if (_current.Length is 0)
            {
                return new PtyReceiveResult(WebSocketMessageType.Close, 0, EndOfMessage: true);
            }
        }

        var count = Math.Min(buffer.Count, _current.Length - _offset);
        Array.Copy(_current, _offset, buffer.Array!, buffer.Offset, count);
        _offset += count;
        return new PtyReceiveResult(WebSocketMessageType.Binary, count, _offset == _current.Length);
    }

    public async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, CancellationToken cancellationToken)
    {
        await Assert.That(messageType).IsEqualTo(WebSocketMessageType.Binary);
        // The test goes on as soon as it has the message, and may then hold the sends that follow this one.
        var gate = _sendGate;
        _ = _received.Writer.TryWrite(BrowserTunnelMessage.Parse([.. buffer]));
        if (gate is not null)
        {
            _ = await gate.Reader.WaitToReadAsync(cancellationToken);
        }
    }

    public Task CloseOutputAsync(CancellationToken cancellationToken)
    {
        IsClosed = true;
        _ = _received.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        IsDisposed = true;
        _ = _sent.Writer.TryComplete();
        ReleaseSends();
    }
}
