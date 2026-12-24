using System.Net.Http.Headers;
using System.Net.WebSockets;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The construction-time connection facts a door outside the HTTP pipeline needs to address the
/// same server the pipeline addresses. The PTY WebSocket upgrade is that door: it builds its own
/// socket, so it cannot reach the endpoint the pipeline holds privately or the credential the
/// decoration policy holds internally. The snapshot is read once at construction exactly as the
/// policies' own snapshot is, so mutating the options object afterwards never changes a built
/// client.
/// </summary>
/// <remarks>
/// Deliberately a class, not a record: a record synthesizes a member-printing
/// <see cref="object.ToString"/>, which would render the <c>Authorization</c> header value. Basic
/// authentication is reversible base64 — that is the password in plaintext, one interpolation away
/// from a log line or an exception message. Nothing here needs value equality, so the type carries
/// no rendering to redact.
/// </remarks>
internal sealed class ConnectionSnapshot
{
    public ConnectionSnapshot(string endpointBase, AuthenticationHeaderValue? authorization, LocationSelector? location,
        HttpMessageHandler? httpHandler, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointBase);

        EndpointBase = endpointBase;
        Authorization = authorization;
        Location = location;
        HttpHandler = httpHandler;
        Time = time;
    }

    /// <summary>Gets the Basic credential every request carries, or null when no password was configured.</summary>
    public AuthenticationHeaderValue? Authorization { get; }

    /// <summary>Gets the normalized request base: scheme, authority, and path prefix without a trailing slash.</summary>
    public string EndpointBase { get; }

    /// <summary>Gets the ambient location a per-call selector merges over member by member.</summary>
    public LocationSelector? Location { get; }

    /// <summary>Gets the caller-owned handler, or null when the SDK built its own handler.</summary>
    public HttpMessageHandler? HttpHandler { get; }

    /// <summary>Gets the client's clock for waits and deadlines outside the HTTP policies.</summary>
    public TimeProvider Time { get; }

    /// <summary>Wraps the caller's fresh socket, which keeps its own transport, or a new one that uses the caller's handler.</summary>
    /// <param name="factory">The caller's factory, or null for a socket of the SDK.</param>
    /// <param name="headers">The handshake headers beside the credential.</param>
    /// <param name="onDisposed">Observes the disposal of the socket.</param>
    /// <returns>The unconnected socket, which carries the credential.</returns>
    public ClientTerminalWebSocket CreateSocket(Func<ClientWebSocket>? factory, IReadOnlyDictionary<string, string>? headers = null,
        Action<ClientWebSocket>? onDisposed = null) =>
        factory is null
            ? new ClientTerminalWebSocket(Authorization, headers, onDisposed, HttpHandler)
            : new ClientTerminalWebSocket(factory() ?? throw new InvalidOperationException("The WebSocketFactory returned null."),
                Authorization, headers, onDisposed);
}
