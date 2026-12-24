using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental;

/// <summary>The one place where real servers make the connections: one that offers the WebSocket and one that does not.</summary>
[ClassDataSource<PinnedOpenCodeServerFixture, OwnedPinnedOpenCodeServerFixture>(Shared = [SharedType.PerTestSession, SharedType.PerTestSession])]
[NotInParallel]
public sealed partial class BrowserTunnelLiveTests(PinnedOpenCodeServerFixture offering, OwnedPinnedOpenCodeServerFixture refusing)
{
    private static readonly RpcDefinition Browser = new("experimental.browser");
    private static readonly RpcMethod<Attachment, string> Attach = Browser.Method("attach", BrowserJson.Default.Attachment, BrowserJson.Default.String);
    private static readonly RpcEventDefinition<Control> Controls = Browser.Event("control", BrowserJson.Default.Control);

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Timeout(60_000)]
    public async Task A_Page_Next_To_The_Server_Should_Come_Through_The_Tunnel_Until_Another_Browser_Takes_Over(bool offered, CancellationToken cancellationToken)
    {
        var server = offered ? offering : refusing.Unwrap();
        _ = server.RpcPlugin ?? throw new InvalidOperationException("The setting is known only of a server that the fixture owns.");
        await using var page = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = HttpStatusCode.OK, Body = "from the server's side" });
        using var workspace = server.CreateWorkspace();
        using var client = server.CreateClient(new LocationSelector { Directory = workspace.Path });
        await LiveReadiness.PluginAsync(client, "opencode.browser", cancellationToken);
        var session = (await client.Sessions.CreateSessionAsync(
            new SessionCreateRequest { Location = new LocationPublicRef { Directory = workspace.Path } }, cancellationToken: cancellationToken)).Session;
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attached = Channel.CreateUnbounded<string>();
        var watching = WatchAsync(client.Events.SubscribeAsync(Controls, CancellationToken.None), attached.Writer, ending.Token);
        await foreach (var state in client.Events.WatchConnectionAsync(cancellationToken))
        {
            if (state.Status == EventConnectionStatus.Connected)
            {
                break;
            }
        }

        var first = await AttachAsync(client, session.Id, attached.Reader, ending.Token);

        await using var tunnel = await client.Experimental.ConnectBrowserTunnelAsync(
            new BrowserTunnelOptions { SessionId = session.Id, ConnectionId = first.ConnectionId }, cancellationToken);
        using var stream = await tunnel.OpenStreamAsync("localhost", page.Endpoint.Port, cancellationToken);
        var request = Encoding.ASCII.GetBytes($"GET /page HTTP/1.1\r\nHost: {page.Endpoint.Authority}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(request.AsMemory(), cancellationToken);
        await stream.CompleteWritesAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        await Assert.That(await reader.ReadToEndAsync(cancellationToken)).EndsWith("from the server's side");
        using var http = new HttpClient(tunnel.CreateHandler());
        await Assert.That(await http.GetStringAsync(new UriBuilder(page.Endpoint) { Host = "localhost" }.Uri, cancellationToken)).IsEqualTo("from the server's side");

        using var waiting = await tunnel.OpenStreamAsync("localhost", page.Endpoint.Port, cancellationToken);
        var cut = waiting.ReadAsync(new byte[1].AsMemory(), cancellationToken).AsTask();

        var second = await AttachAsync(client, session.Id, attached.Reader, ending.Token);
        await Assert.That(await first.Ended.WaitAsync(cancellationToken)).IsEqualTo("replaced");
        await Assert.That(cut).Throws<IOException>();
        if (offered)
        {
            await Assert.That(tunnel.Completion.WaitAsync(cancellationToken)).Throws<OpenCodeTransportException>()
                .WithMessageContaining("replaced", StringComparison.Ordinal);
        }
        else
        {
            await Assert.That(tunnel.Completion.IsCompleted).IsFalse();
            await Assert.That(tunnel.OpenStreamAsync("localhost", page.Endpoint.Port, cancellationToken)).Throws<OpenCodeTransportException>()
                .WithMessageContaining("Browser attachment is unavailable", StringComparison.Ordinal);
        }

        await ending.CancelOnWorkerAsync();
        await Assert.That(second.Ended).Throws<OperationCanceledException>();
        await Assert.That(watching).Throws<OperationCanceledException>();
    }

    /// <summary>Attaches a browser that answers nothing. The call lasts as long as it is attached, and the event says when the server knows it.</summary>
    private static async Task<AttachedBrowser> AttachAsync(OpenCodeClient client, string sessionId, ChannelReader<string> attached, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var ended = client.Rpc.CallAsync(Attach, new Attachment(sessionId, id, Version: 4), cancellationToken: cancellationToken);
        var known = attached.ReadAsync(cancellationToken).AsTask();
        if (await Task.WhenAny((Task)known, ended) == ended)
        {
            throw new InvalidOperationException("The server ended the attachment at once: " + await ended);
        }

        await Assert.That(await known).IsEqualTo(id);
        return new AttachedBrowser(id, ended);
    }

    private static async Task WatchAsync(IAsyncEnumerable<RpcEventPayload<Control>> controls, ChannelWriter<string> attached, CancellationToken cancellationToken)
    {
        await foreach (var control in controls.WithCancellation(cancellationToken))
        {
            if (control.Data.Type is "attached")
            {
                _ = attached.TryWrite(control.Data.ConnectionId);
            }
        }
    }

    internal sealed record AttachedBrowser(string ConnectionId, Task<string?> Ended);

    internal sealed record Attachment([property: JsonPropertyName("sessionID")] string SessionId,
        [property: JsonPropertyName("connectionID")] string ConnectionId, [property: JsonPropertyName("version")] int Version);

    internal sealed record Control([property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("connectionID")] string ConnectionId);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Attachment))]
    [JsonSerializable(typeof(Control))]
    [JsonSerializable(typeof(string))]
    internal sealed partial class BrowserJson : JsonSerializerContext;
}
