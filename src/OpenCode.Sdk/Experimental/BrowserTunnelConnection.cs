using System.Diagnostics.CodeAnalysis;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk;

/// <summary>
/// An open browser tunnel: network connections that the opencode server makes on its side, each as a stream.
/// Disposing it also detaches the browser from its session, unless a newer tunnel of the same browser took its place.
/// With a server that does not offer the tunnel's WebSocket, each step of a stream is an RPC call, and disposing does
/// not detach the browser.
/// </summary>
[Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
public class BrowserTunnelConnection : IAsyncDisposable
{
    private readonly Task? _completion;
    private readonly IBrowserTunnel? _tunnel;

    internal BrowserTunnelConnection(ITerminalWebSocket socket, TimeProvider time)
    {
        _tunnel = new BrowserTunnelMultiplexer(socket, time);
        _completion = _tunnel.Completion;
    }

    internal BrowserTunnelConnection(BrowserTunnelRpc rpc)
    {
        _tunnel = new BrowserTunnelCalls(rpc);
        _completion = _tunnel.Completion;
    }

    /// <summary>Initializes a mocking instance; members invoked without an override throw an instructive failure.</summary>
    protected BrowserTunnelConnection()
    {
    }

    /// <summary>
    /// Gets a task that ends when the tunnel has ended: well after <see cref="DisposeAsync"/>, and otherwise with an
    /// <see cref="OpenCodeTransportException"/> that names the reason, such as another browser that took over the session.
    /// Without the WebSocket the server tells nothing on its own: only disposal ends the task, and the next call fails.
    /// </summary>
    public virtual Task Completion => _completion ?? throw MockSeam.CreateError(nameof(BrowserTunnelConnection), nameof(Completion));

    /// <summary>Opens a connection from the server to a host and port, and ends once the server is connected.</summary>
    /// <param name="host">The host name or IP address as the server sees it; <c>localhost</c> is the server's own machine.</param>
    /// <param name="port">The port, from 1 to 65535.</param>
    /// <param name="cancellationToken">Cancels the opening; an open stream is not affected.</param>
    /// <returns>The connection as a stream, which the caller disposes.</returns>
    /// <remarks>By default the server refuses protected local ports, such as its own, and private networks without a grant for this browser.</remarks>
    /// <exception cref="ArgumentException"><paramref name="host"/> is not a host name or an IP address in ASCII, or <paramref name="port"/> is out of range.</exception>
    /// <exception cref="OpenCodeTransportException">The server refused or could not connect, as many streams are open as it takes (128, or 64 without the WebSocket), or the tunnel has ended.</exception>
    /// <exception cref="ObjectDisposedException">The tunnel was disposed.</exception>
    public virtual Task<BrowserTunnelStream> OpenStreamAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        var tunnel = _tunnel ?? throw MockSeam.CreateError(nameof(BrowserTunnelConnection), nameof(OpenStreamAsync));
        return tunnel.OpenStreamAsync(host, port, cancellationToken);
    }

    /// <summary>
    /// Creates a handler for an <see cref="HttpClient"/> whose requests all go through the tunnel, redirects included. On .NET
    /// Framework, and on .NET 9 and earlier, every program on this machine can use the ports that it opens while it lives.
    /// </summary>
    /// <returns>The handler, which the caller or its <see cref="HttpClient"/> disposes.</returns>
    /// <remarks>
    /// The handler uses no proxy, and keeps its cookies to itself. On .NET 10 and later it opens no port. The older assets have no
    /// way to give <see cref="HttpClient"/> a connection, so there it opens a port on 127.0.0.1 for each host and port that it is
    /// asked for, until it is disposed. Nothing tells it who connects, but a port leads only to its one host and port.
    /// </remarks>
    public virtual HttpMessageHandler CreateHandler() =>
#if NET
        new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (context, cancellationToken) =>
                await OpenStreamAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false),
        };
#else
        new BrowserTunnelHandler(OpenStreamAsync);
#endif

    /// <summary>Ends every stream and closes the tunnel.</summary>
    /// <returns>A task that ends once the connection is closed.</returns>
    public virtual async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (_tunnel is not null)
        {
            await _tunnel.DisposeAsync().ConfigureAwait(false);
        }
    }
}
