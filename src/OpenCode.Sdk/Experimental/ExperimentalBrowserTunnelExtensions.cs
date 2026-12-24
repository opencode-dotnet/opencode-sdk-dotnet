using System.Diagnostics.CodeAnalysis;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk;

/// <summary>Opens the network of the opencode server to a browser that the application has attached to a session.</summary>
[Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
public static class ExperimentalBrowserTunnelExtensions
{
    /// <summary>Opens the tunnel of an attached browser. It makes one attempt, and gives the server 15 seconds for each of its two answers.</summary>
    /// <param name="client">The experimental client providing the root endpoint, credential and clock.</param>
    /// <param name="options">The session and the browser's connection ID.</param>
    /// <param name="cancellationToken">Cancels the opening; an open tunnel is not affected.</param>
    /// <returns>The tunnel, which the caller disposes.</returns>
    /// <remarks>
    /// The browser has to be attached first. A server that has <c>experimental.browser_stream_tunnel</c> switched off, as a
    /// released one by default, carries the streams by RPC calls, which is slower. The upgrade uses the
    /// socket of <see cref="BrowserTunnelOptions.WebSocketFactory"/> when that is set, and what this factory throws comes through
    /// unchanged. Otherwise modern targets use <see cref="OpenCodeClientOptions.HttpHandler"/> when it is set, and downlevel
    /// targets their own transport. The root credential goes to the server with the upgrade.
    /// </remarks>
    /// <exception cref="ArgumentException">The session ID or the connection ID is empty, or the connection ID holds a character that a header cannot carry.</exception>
    /// <exception cref="OpenCodeRpcException">The browser is not attached.</exception>
    /// <exception cref="OpenCodeApiException">The API returned another error.</exception>
    /// <exception cref="OpenCodeTransportException">The transport failed, or the server refused the upgrade or did not answer in time.</exception>
    public static Task<BrowserTunnelConnection> ConnectBrowserTunnelAsync(
        this ExperimentalClient client, BrowserTunnelOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.SessionId) || string.IsNullOrWhiteSpace(options.ConnectionId))
        {
            throw new ArgumentException("A browser tunnel needs the session ID and the connection ID of an attached browser.", nameof(options));
        }

        var pipeline = client.PipelineOrNull ?? throw MockSeam.CreateError(nameof(ExperimentalClient), nameof(ConnectBrowserTunnelAsync));
        return new BrowserTunnelConnector(pipeline, options).ConnectAsync(cancellationToken);
    }
}
