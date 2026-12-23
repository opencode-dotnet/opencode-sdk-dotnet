using System.Text.Json.Serialization.Metadata;

namespace OpenCode.Sdk.Internal;

/// <summary>Calls the browser plugin for one attached browser, each call within upstream's time for it.</summary>
internal sealed class BrowserTunnelRpc(Pipeline pipeline, BrowserTunnelOptions options, LocationSelector? location)
{
    private static readonly RpcDefinition Plugin = new("experimental.browser");

    private static readonly BrowserTunnelJsonContext Json = BrowserTunnelJsonContext.Default;

    private readonly RpcMethodCaller _caller = new(new RpcClient(pipeline));

    public Task<BrowserTunnelTicket?> IssueTicketAsync(CancellationToken cancellationToken) =>
        CallAsync("tunnel.ticket", Input() with { Protocol = BrowserTunnelFrameDecoder.Version }, Json.BrowserTunnelTicket, BrowserTunnelLimits.OpeningTimeout, cancellationToken);

    public Task<string?> OpenAsync(string host, int port, CancellationToken cancellationToken) =>
        CallAsync("tunnel.open", Input() with { Target = new BrowserTunnelTarget(host, port) }, Json.String, BrowserTunnelLimits.OpeningTimeout, cancellationToken);

    /// <summary>Waits for the next bytes as long as the other side takes to send them.</summary>
    public Task<BrowserTunnelRead?> ReadAsync(string tunnelId, CancellationToken cancellationToken) =>
        CallAsync("tunnel.read", Input() with { TunnelId = tunnelId }, Json.BrowserTunnelRead, Timeout.InfiniteTimeSpan, cancellationToken);

    public Task WriteAsync(string tunnelId, ReadOnlyMemory<byte> data, bool end, CancellationToken cancellationToken) =>
        CallAsync("tunnel.write", Input() with { TunnelId = tunnelId, Data = data, End = end }, Json.String, BrowserTunnelLimits.WriteTimeout, cancellationToken);

    public Task CloseAsync(string tunnelId, CancellationToken cancellationToken) =>
        CallAsync("tunnel.close", Input() with { TunnelId = tunnelId }, Json.String, BrowserTunnelLimits.CloseTimeout, cancellationToken);

    private BrowserTunnelRpcInput Input() => new() { SessionId = options.SessionId, ConnectionId = options.ConnectionId };

    private Task<T?> CallAsync<T>(string method, BrowserTunnelRpcInput input, JsonTypeInfo<T> output, TimeSpan limit, CancellationToken cancellationToken) =>
        BrowserTunnelDeadline.RunAsync(
            token => _caller.CallAsync(Plugin.Method(method, Json.BrowserTunnelRpcInput, output), input, location, requestOptions: null, token),
            limit, pipeline.Connection.Time, cancellationToken);
}
