using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Connection;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Tests.Link.Support;

namespace OpenCode.Sdk.Machines.Tests.Support;

/// <summary>
/// The server's side of a link in memory: the socket that the machine gets, and what a test does as the server. It
/// answers the handshake with OpenCode's recorded messages. After it, it uses the product's own ciphers with the two
/// directions swapped, so it proves what the machine does and not the bytes on the wire.
/// </summary>
internal sealed class MachinePeer : ITerminalWebSocket
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    private readonly Channel<byte[]> _toMachine = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<JsonObject> _fromMachine = Channel.CreateUnbounded<JsonObject>();
    private readonly Queue<byte[]> _handshake;
    private readonly RecordedLink _recorded;
    private readonly LinkSession _session;
    private readonly LinkFrameReader _reader;
    private readonly LinkFrameWriter _writer;
    private ArraySegment<byte> _rest = new([]);
    private bool _isWithinMessage;

    private MachinePeer(RecordedLink recorded, LinkKeys keys)
    {
        _recorded = recorded;
        _session = new LinkSession(keys);
        _reader = new LinkFrameReader(_session);
        _writer = new LinkFrameWriter(_session);
        var welcome = new byte[recorded.Output("welcome").Length];
        _ = _session.Send.Encrypt([], new ArraySegment<byte>(Encoding.UTF8.GetBytes(recorded.InputText("machine"))), welcome);
        _handshake = new Queue<byte[]>([recorded.Output("message_2"), welcome]);
    }

    public WebSocketCloseStatus? CloseStatus { get; private set; }

    public string? CloseStatusDescription => null;

    /// <summary>Gets a message once the machine has let the socket go.</summary>
    public Channel<bool> Disposed { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>Gets or sets whether the socket refuses the next send, as one that has just closed does.</summary>
    public bool RefusesSends { get; set; }

    public Uri? Link { get; private set; }

    /// <summary>Gets or sets what each message of the machine waits for, as on a slow connection.</summary>
    public Channel<bool>? SendGate { get; set; }

    /// <summary>Gets how often the machine has opened a connection.</summary>
    public int Connections { get; private set; }

    public static async Task<MachinePeer> CreateAsync(string? stallsAt = null)
    {
        var keys = new LinkKeys(await RecordedLink.LoadComputedAsync("server_key"), await RecordedLink.LoadComputedAsync("machine_key"));
        return new MachinePeer(await RecordedLink.LoadAsync(), keys) { StallsAt = stallsAt };
    }

    /// <summary>Gets a message once the server has left the machine waiting where <see cref="StallsAt"/> says.</summary>
    public Channel<bool> Stalled { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>
    /// Gets where the server stops to answer: in the "upgrade", in the "handshake", or never. At the "welcome" it takes the
    /// machine's proof and then closes.
    /// </summary>
    public string? StallsAt { get; init; }

    /// <summary>Joins as the recorded machine, or connects again without the join string's secret.</summary>
    /// <param name="files">The machine's files.</param>
    /// <param name="address">The server's address.</param>
    /// <param name="isPaired">Whether the machine has joined before.</param>
    /// <param name="next">The same server as the machine meets it on a second connection.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    public async Task<OpenCodeMachine> JoinAsync(MachineFiles files, string address = "https://server.test", bool isPaired = false,
        MachinePeer? next = null, CancellationToken cancellationToken = default)
    {
        var serverKey = _recorded.Output("home_identity");
        var pairing = new MachinePairing(serverKey, new MachineIdentity(_recorded.Input("worker_seed")), [new Uri(address)]);
        var connector = new MachineConnector(pairing, isPaired ? null : _recorded.Input("secret"), new MachineOptions { Files = files },
            createHandshake: () => (Connections > 1 && next is not null ? next : this)._recorded.CreateHandshake(serverKey, isPaired), open: async (link, token) =>
            {
                Link = link;
                if (++Connections > 1 && next is not null)
                {
                    return next;
                }

                if (StallsAt is "upgrade")
                {
                    _ = Stalled.Writer.TryWrite(true);
                    _ = await _toMachine.Reader.WaitToReadAsync(token);
                }

                return this;
            });
        return await connector.ConnectAsync(cancellationToken);
    }

    /// <summary>Takes the machine's next message.</summary>
    public Task<JsonObject> NextAsync() => _fromMachine.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);

    /// <summary>Asks for a file call and takes its answer.</summary>
    public Task<JsonObject> CallAsync(string call, string path, params KeyValuePair<string, JsonNode?>[] more)
    {
        Send(new JsonObject([new("type", "fs"), new("req", 7), new("call", call), new(call is "move" ? "from" : "path", path), .. more]));
        return NextAsync();
    }

    public void Send(JsonObject message)
    {
        var bytes = new ArraySegment<byte>(Encoding.UTF8.GetBytes(message.ToJsonString()));
        for (var offset = 0; offset < bytes.Count; offset += LinkFrame.PieceSize)
        {
            SendRaw([.. _writer.Write(bytes, offset)]);
        }
    }

    /// <summary>Sends only the first frame of a message that has more.</summary>
    public void SendFirstPiece(JsonObject message) =>
        SendRaw([.. _writer.Write(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message.ToJsonString())), offset: 0)]);

    public void SendRaw(byte[] frame) => _ = _toMachine.Writer.TryWrite(frame);

    /// <summary>Closes as OpenCode's server does, whatever the reason.</summary>
    public void Close()
    {
        CloseStatus = WebSocketCloseStatus.PolicyViolation;
        SendRaw([]);
    }

    public async Task<PtyReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        if (_rest.Count is 0)
        {
            // A socket that the machine has let go fails a receive like this, and the shared core knows it.
            ObjectDisposedException.ThrowIf(!await _toMachine.Reader.WaitToReadAsync(cancellationToken), this);
            _ = _toMachine.Reader.TryRead(out var frame);
            _rest = new ArraySegment<byte>(frame!);
        }

        var piece = _rest.AsMemory(0, Math.Min(buffer.Count, _rest.Count));
        piece.CopyTo(buffer.AsMemory());
        _rest = new ArraySegment<byte>(_rest.Array!, _rest.Offset + piece.Length, _rest.Count - piece.Length);
        return new PtyReceiveResult(piece.Length is 0 ? WebSocketMessageType.Close : WebSocketMessageType.Binary, piece.Length, _rest.Count is 0);
    }

    public Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, CancellationToken cancellationToken)
    {
        if (RefusesSends)
        {
            throw new InvalidOperationException("The socket is not connected.");
        }

        if (StallsAt is "handshake")
        {
            _ = Stalled.Writer.TryWrite(true);
        }
        else if (_handshake.Count is 1 && StallsAt is "welcome")
        {
            Close();
        }
        else if (_handshake.Count > 0)
        {
            SendRaw(_handshake.Dequeue());
        }
        else
        {
            return TakeAsync(buffer, cancellationToken);
        }

        return Task.CompletedTask;
    }

    private async Task TakeAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        if (SendGate is not null && !_isWithinMessage)
        {
            _ = await SendGate.Reader.ReadAsync(cancellationToken);
        }

        var read = _reader.Read(buffer);
        _isWithinMessage = read is null;
        if (read is { } message)
        {
            _ = _fromMachine.Writer.TryWrite(JsonNode.Parse(message.AsSpan())!.AsObject());
        }
    }

    public Task CloseOutputAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
        _ = Disposed.Writer.TryWrite(true);
        _ = _toMachine.Writer.TryComplete();
        _session.Dispose();
        _recorded.Dispose();
    }
}
