using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental;

/// <summary>
/// The same rules for both handlers. The server is reached only through the tunnel, and a decoy listens on this machine at
/// the address that the caller names, as somebody's own development server would.
/// </summary>
public sealed class BrowserTunnelHandlerTests
{
    [Test]
    [Arguments("/relative", "GET", "")]
    [Arguments("/same-address", "GET", "")]
    [Arguments("/other-name", "GET", "")]
    [Arguments("/kept", "POST", "form")]
    public async Task Redirects_Should_Stay_In_The_Tunnel(string path, string method, string body)
    {
        await using var decoy = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = HttpStatusCode.OK, Body = "wrong machine" });
        var page = new UriBuilder(decoy.Endpoint) { Host = path is "/other-name" ? "app.test" : "localhost", Path = "/page" }.Uri;
        await using var server = LoopbackHttpServer.Start(requested => new LoopbackHttpResponse
        {
            StatusCode = requested switch { "/page" => HttpStatusCode.OK, "/kept" => HttpStatusCode.TemporaryRedirect, _ => HttpStatusCode.Redirect },
            Location = requested switch { "/page" => null, "/relative" => "/page", _ => page.AbsoluteUri },
            Body = requested,
        });
        await using var tunnel = new Tunnel(() => TcpChannel.ConnectAsync(server.Endpoint));
        using var http = new HttpClient(tunnel.CreateHandler());
        http.DefaultRequestHeaders.ProxyAuthorization = new AuthenticationHeaderValue("Basic", "secret");
        using var form = new StringContent("form");

        using var response = await http.PostAsync(new UriBuilder(decoy.Endpoint) { Host = "localhost", Path = path }.Uri, form).WaitAsync(HangGuard.Bound);

        await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("/page");
        await Assert.That(response.RequestMessage!.RequestUri).IsEqualTo(page);
        var last = server.Requests[^1];
        await Assert.That((last.Method, last.Body, last.Headers["Host"])).IsEqualTo((method, body, page.Authority));
        await Assert.That(last.Headers.Keys).DoesNotContain("Proxy-Authorization");
        await Assert.That(decoy.Requests).IsEmpty();
    }

    [Test]
    public async Task Cookies_Should_Stay_With_Their_Host_And_Beside_The_Callers_Own()
    {
        await using var server = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = HttpStatusCode.OK, SetCookie = "id=7; Path=/" });
        await using var tunnel = new Tunnel(() => TcpChannel.ConnectAsync(server.Endpoint));
        using var invoker = new HttpMessageInvoker(tunnel.CreateHandler());
        using var request = new HttpRequestMessage();
        _ = request.Headers.TryAddWithoutValidation("Cookie", "own=1");

        // One request sent again, as a handler that retries does.
        foreach (var host in new[] { "localhost", "app.test", "localhost", "localhost" })
        {
            request.RequestUri = new UriBuilder(server.Endpoint) { Host = host }.Uri;
            using var response = await invoker.SendAsync(request, CancellationToken.None).WaitAsync(HangGuard.Bound);
        }

        await Assert.That(string.Join('|', server.Requests.Select(static sent => sent.Headers["Cookie"]))).IsEqualTo("own=1|own=1|own=1; id=7|own=1; id=7");
    }

    [Test]
    public async Task A_Refusal_Should_Reach_The_Caller_For_Each_Port_Of_A_Host()
    {
        await using var tunnel = new Tunnel(static () => throw new NotSupportedException("The port is protected."));
        using var http = new HttpClient(tunnel.CreateHandler());

        foreach (var address in new[] { "http://b\u00fccher.test/", "https://b\u00fccher.test/" })
        {
            var failure = await Assert.That(http.GetStringAsync(new Uri(address)).WaitAsync(HangGuard.Bound)).Throws<HttpRequestException>();
            await Assert.That(failure!.ToString()).Contains("The port is protected.");
        }

        await Assert.That(string.Join('|', tunnel.Targets.Distinct(StringComparer.Ordinal))).IsEqualTo("xn--bcher-kva.test:80|xn--bcher-kva.test:443");
    }

    [Test]
    public async Task A_Broken_Answer_Should_Not_Look_Complete()
    {
        await using var tunnel = new Tunnel(static () => Task.FromResult<IBrowserTunnelChannel>(new BreakingChannel()));
        using var http = new HttpClient(tunnel.CreateHandler());

        await Assert.That(http.GetStringAsync(new Uri("http://localhost:3000/")).WaitAsync(HangGuard.Bound)).Throws<HttpRequestException>();
    }

    [Test]
    public async Task An_Abandoned_Request_Should_End_Its_Connection_On_The_Server()
    {
        await using var server = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = HttpStatusCode.OK, Body = "first", KeepOpen = true });
        await using var tunnel = new Tunnel(() => TcpChannel.ConnectAsync(server.Endpoint));
        using var http = new HttpClient(tunnel.CreateHandler());

        (await http.GetAsync(new Uri("http://localhost:3000/"), HttpCompletionOption.ResponseHeadersRead).WaitAsync(HangGuard.Bound)).Dispose();

        await server.ClientDisconnected.WaitAsync(HangGuard.Bound);
    }

#if !NET
    [Test]
    public async Task The_Local_Port_Should_Close_With_Its_Connections()
    {
        var never = System.Threading.Channels.Channel.CreateUnbounded<BrowserTunnelStream>();
        using var accepted = new SemaphoreSlim(0);
        using var forwarder = new BrowserTunnelForwarder(token =>
        {
            _ = accepted.Release();
            return never.Reader.ReadAsync(token).AsTask();
        });
        using var open = new TcpClient();
        await open.ConnectAsync(IPAddress.Loopback, forwarder.Port);
        await Assert.That(await accepted.WaitAsync(HangGuard.Bound)).IsTrue();

        forwarder.Dispose();

        await Assert.That(async () => _ = await open.GetStream().ReadAsync(new byte[1], 0, 1).WaitAsync(HangGuard.Bound)).Throws<IOException>();
        using var late = new TcpClient();
        await Assert.That(late.ConnectAsync(IPAddress.Loopback, forwarder.Port).WaitAsync(HangGuard.Bound)).Throws<SocketException>();
    }
#endif

    private sealed class Tunnel(Func<Task<IBrowserTunnelChannel>> connect) : BrowserTunnelConnection
    {
        public List<string> Targets { get; } = [];

        public override async Task<BrowserTunnelStream> OpenStreamAsync(string host, int port, CancellationToken cancellationToken = default)
        {
            lock (Targets)
            {
                Targets.Add(host + ":" + port.ToString(CultureInfo.InvariantCulture));
            }

            return new BrowserTunnelChannelStream(await connect());
        }
    }

    /// <summary>A plain connection in place of the server's own.</summary>
    private sealed class TcpChannel : IBrowserTunnelChannel, IDisposable
    {
        private readonly TcpClient _client = new();

        public static async Task<IBrowserTunnelChannel> ConnectAsync(Uri server)
        {
            var channel = new TcpChannel();
            await channel._client.ConnectAsync(server.Host, server.Port);
            return channel;
        }

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => _client.GetStream().ReadAsync(buffer, cancellationToken);

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) => _client.GetStream().WriteAsync(buffer, cancellationToken);

        public Task CompleteWritesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Abandon(Exception reason) => Dispose();

        public void Dispose() => _client.Close();
    }

    /// <summary>Answers without a length, and breaks off.</summary>
    private sealed class BreakingChannel : IBrowserTunnelChannel
    {
        private bool _answered;

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (_answered)
            {
                throw new IOException("The connection broke.");
            }

            _answered = true;
            return Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\nhalf a pa", buffer.Span);
        }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) => default;

        public Task CompleteWritesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Abandon(Exception reason)
        {
        }
    }
}
