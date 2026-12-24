using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;

namespace OpenCode.Sdk;

/// <summary>Names the browser whose tunnel is opened: one that the application has already attached to a session.</summary>
[Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
public sealed record BrowserTunnelOptions
{
    /// <summary>Gets the session that the browser is attached to.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the connection ID that the application chose when it attached the browser.</summary>
    public required string ConnectionId { get; init; }

    /// <summary>Gets the location of the session; the client's own location applies when this is null.</summary>
    public LocationSelector? Location { get; init; }

    /// <summary>
    /// Gets a factory for a fresh, unconnected socket for this connection, for example to check the server's certificate where
    /// <see cref="OpenCodeClientOptions.HttpHandler"/> has no effect. The SDK owns the socket and sends the client's credential
    /// through it, in place of an <c>Authorization</c> header that the factory set. The socket keeps its own transport, so the
    /// handler is not used for it on any target. A server without the fast form of the tunnel needs no socket, and the factory
    /// is not called.
    /// </summary>
    public Func<ClientWebSocket>? WebSocketFactory { get; init; }
}
