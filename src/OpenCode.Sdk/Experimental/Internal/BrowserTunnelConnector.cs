using System.Globalization;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Opens a tunnel as upstream's desktop does: a single-use ticket from the browser plugin's RPC, then an upgrade that
/// carries it in a header, because a URL can reach a log.
/// </summary>
internal sealed class BrowserTunnelConnector(Pipeline pipeline, BrowserTunnelOptions options)
{
    private const string Path = "/api/experimental/browser/tunnel";

    private static readonly RpcMethod<BrowserTunnelTicketRequest, BrowserTunnelTicket> IssueTicket = new RpcDefinition("experimental.browser")
        .Method("tunnel.ticket", BrowserTunnelJsonContext.Default.BrowserTunnelTicketRequest, BrowserTunnelJsonContext.Default.BrowserTunnelTicket);

    private readonly ConnectionSnapshot _connection = pipeline.Connection;

    public async Task<BrowserTunnelConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        // The ticket is bound to the location, so both requests have to name the same one.
        var location = LocationMerge.Resolve(options.Location, _connection.Location);
        var request = new BrowserTunnelTicketRequest { SessionId = options.SessionId, ConnectionId = options.ConnectionId };
        var ticket = await InTimeAsync(token => new RpcMethodCaller(new RpcClient(pipeline))
            .CallAsync(IssueTicket, request, location, requestOptions: null, token), cancellationToken).ConfigureAwait(false);
        if (ticket is not { Protocol: BrowserTunnelFrameDecoder.Version, Path: Path })
        {
            throw new OpenCodeTransportException("The opencode server offered a browser tunnel that this SDK does not know.");
        }

        ClientTerminalWebSocket socket;
        try
        {
            socket = new ClientTerminalWebSocket(_connection.Authorization, Headers(ticket), onDisposed: null, _connection.HttpHandler);
        }
        catch (PlatformNotSupportedException exception)
        {
            throw new OpenCodeTransportException("The opencode browser tunnel could not be constructed on this platform.", exception);
        }

        try
        {
            _ = await UpgradeAsync(socket, Address(location), cancellationToken).ConfigureAwait(false);
            return new BrowserTunnelConnection(socket, _connection.Time);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private Task<bool> UpgradeAsync(ClientTerminalWebSocket socket, Uri address, CancellationToken cancellationToken) => InTimeAsync(async token =>
    {
        await socket.ConnectAsync(address, options.SessionId, new BrowserTunnelUpgradeFailurePolicy(), token).ConfigureAwait(false);
        return true;
    }, cancellationToken);

    private async Task<T> InTimeAsync<T>(Func<CancellationToken, Task<T>> answer, CancellationToken cancellationToken)
    {
        using var timeout = TimedCancellation.Create(BrowserTunnelLimits.OpeningTimeout, _connection.Time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await answer(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            throw cancellationToken.IsCancellationRequested
                ? FailureClassification.CallerCancellation(exception, exception.Message, cancellationToken)
                : new OpenCodeTransportException(
                    "The opencode server did not open the browser tunnel in time.", new TimeoutException(exception.Message, exception));
        }
    }

    private Dictionary<string, string> Headers(BrowserTunnelTicket ticket) => new(StringComparer.Ordinal)
    {
        ["x-opencode-browser-ticket"] = ticket.Ticket,
        ["x-opencode-browser-session"] = options.SessionId,
        ["x-opencode-browser-connection"] = options.ConnectionId,
        ["x-opencode-browser-protocol"] = ticket.Protocol.ToString(CultureInfo.InvariantCulture),
    };

    private Uri Address(LocationSelector? location)
    {
        var query = new QueryStringBuilder();
        query.AddLocation("location", location);
        return new Uri(WebSocketSchemePolicy.ToWebSocketScheme(_connection.EndpointBase) + Path + query.Value, UriKind.Absolute);
    }
}
