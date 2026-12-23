namespace OpenCode.Sdk.Internal;

/// <summary>A tunnel by either way: one WebSocket for all streams, or upstream's older way of one RPC call per step.</summary>
internal interface IBrowserTunnel : IAsyncDisposable
{
    public Task Completion { get; }

    public Task<BrowserTunnelStream> OpenStreamAsync(string host, int port, CancellationToken cancellationToken);
}
