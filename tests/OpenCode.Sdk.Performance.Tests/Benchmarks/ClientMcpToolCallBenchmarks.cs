using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// One call of an application's tool over an open client-hosted MCP connection, from the received
/// <c>tools/call</c> message to the sent answer: receive, parse, invoke, build the answer, send.
/// </summary>
/// <remarks>
/// The tool returns a result made in setup, so its own work is one completed task. What the SDK adds is
/// <see cref="CallToolAsync"/> minus <see cref="ExchangeWithoutSdkAsync"/>; the small answer shows
/// the fixed cost and the large one the cost per byte. The wire figures describe the answer.
/// </remarks>
[MemoryDiagnoser]
public class ClientMcpToolCallBenchmarks : IAsyncDisposable
{
    private const int SmallCharacters = 100;
    private const int LargeCharacters = 256_000;

    private const string CallParameters =
        """{"name":"read","arguments":{"path":"src/Transport.cs"},"_meta":{"ai.opencode/sessionID":"ses_bench0000000000000000001"}}""";

    private static readonly byte[] Request = Encoding.UTF8.GetBytes(
        """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":""" + CallParameters + "}");

    private readonly byte[] _receiveBuffer = new byte[Request.Length];
    private MessageSocket? _socket;
    private MessageSocket? _rawSocket;
    private ClientMcpConnection? _connection;

    public static IEnumerable<WireFixture> Fixtures()
    {
        yield return Answer("text-100", SmallCharacters);
        yield return Answer("text-256k", LargeCharacters);
    }

    [ParamsSource(nameof(Fixtures))]
    public WireFixture Fixture { get; set; } = null!;

    /// <summary>
    /// Opens the connection and proves that a call sends exactly the expected answer, which is
    /// written out here and not taken from the SDK, and that the raw row exchanges the same bytes.
    /// </summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        using var answer = JsonDocument.Parse(Fixture.Body);
        var text = answer.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        var result = new ClientMcpToolResult { Content = [ClientMcpContent.FromText(text)] };
        var options = new ClientMcpOptions
        {
            Name = "app",
            Tools = [new ClientMcpTool { Name = "read", Handler = (_, _) => Task.FromResult(result) }],
        };
        _rawSocket = new MessageSocket();
        _socket = new MessageSocket();
        _connection = new ClientMcpConnection(options, TimeProvider.System, () => _socket, static (socket, _) => Task.FromResult(socket));

        _socket.CopyNext = true;
        var sent = await _socket.ExchangeAsync(Request).ConfigureAwait(false);
        if (!sent.AsSpan().SequenceEqual(Fixture.Bytes))
        {
            throw new InvalidOperationException("The tool call did not send exactly its expected answer.");
        }

        if (await ExchangeWithoutSdkAsync().ConfigureAwait(false) != Fixture.WireBytes)
        {
            throw new InvalidOperationException("The raw exchange did not send the whole answer.");
        }
    }

    /// <summary>The complete tool call.</summary>
    [Benchmark]
    public async Task<int> CallToolAsync()
    {
        var sent = await _socket!.ExchangeAsync(Request).ConfigureAwait(false);
        return sent.Count;
    }

    /// <summary>The harness floor: the same two messages through the same kind of socket, no SDK.</summary>
    [Benchmark]
    public async Task<int> ExchangeWithoutSdkAsync()
    {
        var exchange = _rawSocket!.ExchangeAsync(Request);
        _ = await _rawSocket.ReceiveAsync(new ArraySegment<byte>(_receiveBuffer), CancellationToken.None).ConfigureAwait(false);
        await _rawSocket.SendAsync(new ArraySegment<byte>(Fixture.Bytes), WebSocketMessageType.Text, CancellationToken.None).ConfigureAwait(false);
        var sent = await exchange.ConfigureAwait(false);
        return sent.Count;
    }

    [GlobalCleanup]
    public ValueTask CleanupAsync() => DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }

        _socket?.Dispose();
        _rawSocket?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>The answer to <see cref="Request"/>: one text part of 100-character lines.</summary>
    private static WireFixture Answer(string name, int characters)
    {
        // The prompt body is the object {"text":"..."}, so its members complete the text part.
        var text = Encoding.UTF8.GetString(BenchmarkFixtures.SessionPromptTextBody(characters, newlines: true));
        var body = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":7,"result":{"content":[{"type":"text",""" + text[1..] + "]}}");
        return new WireFixture(name, body, items: 1, payloadBytesPerItem: characters);
    }

    /// <summary>
    /// An open connection that delivers a message when the benchmark hands it one and hands back
    /// what is sent. It keeps the sender's array and copies nothing, unless setup asks for one copy to read:
    /// the SDK clears its array after the send and rents it again.
    /// </summary>
    private sealed class MessageSocket : ITerminalWebSocket
    {
        private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<ArraySegment<byte>> _sent = Channel.CreateUnbounded<ArraySegment<byte>>();

        /// <summary>Gets or sets whether the next message is copied before the sender takes its array back.</summary>
        public bool CopyNext { get; set; }

        public WebSocketCloseStatus? CloseStatus => null;

        public string? CloseStatusDescription => null;

        /// <summary>Delivers one message and waits for the next one sent.</summary>
        public async Task<ArraySegment<byte>> ExchangeAsync(byte[] message)
        {
            _ = _received.Writer.TryWrite(message);
            return await _sent.Reader.ReadAsync().ConfigureAwait(false);
        }

        public async Task<PtyReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var message = await _received.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            message.AsSpan().CopyTo(buffer.AsSpan());
            return new PtyReceiveResult(WebSocketMessageType.Text, message.Length, EndOfMessage: true);
        }

        public Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, CancellationToken cancellationToken)
        {
            _ = _sent.Writer.TryWrite(CopyNext ? new ArraySegment<byte>([.. buffer]) : buffer);
            CopyNext = false;
            return Task.CompletedTask;
        }

        public Task CloseOutputAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }
}
