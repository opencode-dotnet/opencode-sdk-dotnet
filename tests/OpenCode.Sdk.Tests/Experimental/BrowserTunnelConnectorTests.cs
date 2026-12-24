using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Experimental.Support;
using OpenCode.Sdk.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Experimental;

public sealed class BrowserTunnelConnectorTests : IDisposable
{
    private const string Ticket = "single-use";
    private const string TunnelPath = "/api/experimental/browser/tunnel";

    private readonly LoopbackUpgradeListener _server = new();

    [Test]
    public async Task ConnectBrowserTunnelAsync_Should_Carry_The_Ticket_In_A_Header_And_Open_Streams()
    {
        using var client = Client();
        var connecting = client.Experimental.ConnectBrowserTunnelAsync(Options());

        var ticketCall = await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound);
        await Assert.That(ticketCall.Request.Url!.AbsolutePath).IsEqualTo("/api/rpc/experimental.browser/tunnel.ticket");
        await Assert.That(ticketCall.Request.Url.Query).IsEqualTo("?location[directory]=%2Fwork");
        using (var reader = new StreamReader(ticketCall.Request.InputStream))
        {
            await Assert.That(await reader.ReadToEndAsync()).IsEqualTo("""{"input":{"sessionID":"ses_1","connectionID":"browser-1","protocol":1}}""");
        }

        var credential = ticketCall.Request.Headers["Authorization"];
        await AnswerAsync(ticketCall, 200, TicketBody());
        var upgrade = await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound);
        await Assert.That(upgrade.Request.Url!.PathAndQuery).IsEqualTo(TunnelPath + "?location[directory]=%2Fwork");
        await Assert.That(upgrade.Request.Headers["Authorization"]).IsNotNull().And.IsEqualTo(credential);
        string[] names = ["ticket", "session", "connection", "protocol"];
        await Assert.That(string.Join(' ', names.Select(name => upgrade.Request.Headers["x-opencode-browser-" + name])))
            .IsEqualTo(Ticket + " ses_1 browser-1 1");

        using var peer = (await upgrade.AcceptWebSocketAsync(subProtocol: null)).WebSocket;
        var tunnel = await connecting.WaitAsync(HangGuard.Bound);
        var opening = tunnel.OpenStreamAsync("localhost", 3000);
        var open = await ReceiveAsync(peer);
        await Assert.That(open.Type).IsEqualTo(BrowserTunnelMessage.Open);
        await SendAsync(peer, new BrowserTunnelMessage(BrowserTunnelMessage.Opened, open.StreamId, [0, 1, 0, 0]));
        await SendAsync(peer, new BrowserTunnelMessage(BrowserTunnelMessage.Data, open.StreamId, [1, 2, 3]));
        await SendAsync(peer, new BrowserTunnelMessage(BrowserTunnelMessage.Finish, open.StreamId, []));
        using var received = new MemoryStream();
        await (await opening.WaitAsync(HangGuard.Bound)).CopyToAsync(received).WaitAsync(HangGuard.Bound);
        await Assert.That(received.ToArray()).IsEquivalentTo(new byte[] { 1, 2, 3 }, CollectionOrdering.Matching);

        var closing = tunnel.DisposeAsync().AsTask();
        await Assert.That((await ReceiveAsync(peer)).Type).IsEqualTo(BrowserTunnelMessage.GoAway);
        await closing.WaitAsync(HangGuard.Bound);
        await tunnel.Completion;
    }

    [Test]
    [Arguments("Browser attachment is unavailable; its network connections were closed.")]
    [Arguments("Browser stream tunnel is disabled")]
    public async Task ConnectBrowserTunnelAsync_Should_Not_Take_The_Older_Way_After_Another_Refusal(string message)
    {
        using var client = Client();
        var connecting = client.Experimental.ConnectBrowserTunnelAsync(Options());

        await AnswerAsync(await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound), 400,
            $$$"""{"_tag":"RpcError","type":"unavailable","message":"{{{message}}}","data":{}}""");

        var failure = await Assert.That(connecting.WaitAsync(HangGuard.Bound)).Throws<OpenCodeRpcException>();
        await Assert.That(failure!.Message).IsEqualTo(message);
    }

    [Test]
    [Arguments(2, TunnelPath)]
    [Arguments(1, "/somewhere/else")]
    public async Task ConnectBrowserTunnelAsync_Should_Not_Follow_A_Ticket_To_An_Unknown_Tunnel(int protocol, string path)
    {
        using var client = Client();
        var connecting = client.Experimental.ConnectBrowserTunnelAsync(Options());

        await AnswerAsync(await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound), 200, TicketBody(protocol, path));

        await Assert.That(connecting.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task ConnectBrowserTunnelAsync_Should_Report_A_Refused_Upgrade_Without_The_Ticket()
    {
        using var client = Client();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Own", "yes");
        var connecting = client.Experimental.ConnectBrowserTunnelAsync(Options() with { WebSocketFactory = () => socket });
        await AnswerAsync(await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound), 200, TicketBody());

        var upgrade = await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound);
        await Assert.That(upgrade.Request.Headers["X-Own"]).IsEqualTo("yes");
        await AnswerAsync(upgrade, 403, string.Empty);

        var failure = await Assert.That(connecting.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
        await Assert.That(failure!.ToString()).DoesNotContain(Ticket);
        await Assert.That(socket.State).IsEqualTo(WebSocketState.Closed);
        await Assert.That(failure.Message).Contains("HTTP 403");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConnectAsync_Should_Give_Up_When_The_Server_Does_Not_Answer(bool answerTicket)
    {
        var time = new ManualTimeProvider();
        using var pipeline = Pipeline.Create(ClientOptions(), time);
        var connecting = new BrowserTunnelConnector(pipeline, Options()).ConnectAsync(CancellationToken.None);
        var request = await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound);
        if (answerTicket)
        {
            await AnswerAsync(request, 200, TicketBody());
            _ = await _server.Listener.GetContextAsync().WaitAsync(HangGuard.Bound);
        }

        time.Advance(TimeSpan.FromSeconds(15));

        await Assert.That(connecting.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
    }

    [Test]
    [Arguments("", "browser-1")]
    [Arguments("ses_1", " ")]
    public async Task ConnectBrowserTunnelAsync_Should_Refuse_A_Missing_Id(string sessionId, string connectionId)
    {
        using var client = Client();
        await Assert.That(async () => _ = await client.Experimental.ConnectBrowserTunnelAsync(
            new BrowserTunnelOptions { SessionId = sessionId, ConnectionId = connectionId })).Throws<ArgumentException>();
    }

    public void Dispose() => _server.Dispose();

    private static BrowserTunnelOptions Options() => new() { SessionId = "ses_1", ConnectionId = "browser-1" };

    private static string TicketBody(int protocol = 1, string path = TunnelPath) => new JsonObject
    {
        ["output"] = new JsonObject { ["ticket"] = Ticket, ["expiresIn"] = 60, ["protocol"] = protocol, ["path"] = path },
    }.ToJsonString();

    private static async Task AnswerAsync(HttpListenerContext context, int status, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.OutputStream.WriteAsync(bytes.AsMemory());
        context.Response.Close();
    }

    private static async Task<BrowserTunnelMessage> ReceiveAsync(WebSocket peer)
    {
        var buffer = new byte[1024];
        var received = await peer.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).WaitAsync(HangGuard.Bound);
        return BrowserTunnelMessage.Parse([.. buffer.Take(received.Count)]);
    }

    private static Task SendAsync(WebSocket peer, BrowserTunnelMessage message) =>
        peer.SendAsync(new ArraySegment<byte>(message.ToBytes()), WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);

    private OpenCodeClient Client() => new(ClientOptions());

    private OpenCodeClientOptions ClientOptions() => new()
    {
        Endpoint = new Uri(_server.Listener.Prefixes.Single()),
        Username = "opencode",
        Password = "secret",
        Location = new LocationSelector { Directory = "/work" },
    };
}
