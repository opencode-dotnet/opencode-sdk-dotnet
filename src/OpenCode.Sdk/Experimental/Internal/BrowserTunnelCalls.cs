namespace OpenCode.Sdk.Internal;

/// <summary>
/// Upstream's older way, for a server that does not offer the WebSocket: each open, read, write and close is an RPC
/// call. The server tells nothing on its own here, so <see cref="Completion"/> ends only through disposal.
/// </summary>
internal sealed class BrowserTunnelCalls : IBrowserTunnel
{
    private readonly HashSet<BrowserTunnelCallChannel> _channels = [];
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly BrowserTunnelRpc _rpc;
    private bool _disposed;

    public BrowserTunnelCalls(BrowserTunnelRpc rpc)
    {
        _rpc = rpc;
        Completion = _completion.Task;
    }

    public Task Completion { get; }

    public async Task<BrowserTunnelStream> OpenStreamAsync(string host, int port, CancellationToken cancellationToken)
    {
        BrowserTunnelAddress.Check(host, port);
        ObjectDisposedException.ThrowIf(_disposed, typeof(BrowserTunnelConnection));
        string? id;
        try
        {
            id = await _rpc.OpenAsync(host, port, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenCodeApiException exception)
        {
            throw new OpenCodeTransportException($"The opencode server did not open the browser tunnel stream: {exception.Message}", exception);
        }

        var channel = new BrowserTunnelCallChannel(_rpc, id ?? throw new OpenCodeTransportException("The opencode server opened a browser tunnel stream without an ID."), Forget);
        lock (_gate)
        {
            if (!_disposed)
            {
                _ = _channels.Add(channel);
                return new BrowserTunnelChannelStream(channel);
            }
        }

        var disposed = new ObjectDisposedException(nameof(BrowserTunnelConnection));
        await channel.CloseAsync(disposed).ConfigureAwait(false);
        throw disposed;
    }

    public async ValueTask DisposeAsync()
    {
        BrowserTunnelCallChannel[] channels;
        lock (_gate)
        {
            _disposed = true;
            channels = [.. _channels];
        }

        var reason = new OpenCodeTransportException("The opencode browser tunnel was disposed.");
        await Task.WhenAll(channels.Select(channel => channel.CloseAsync(reason))).ConfigureAwait(false);
        _ = _completion.TrySetResult(true);
    }

    private void Forget(BrowserTunnelCallChannel channel)
    {
        lock (_gate)
        {
            _ = _channels.Remove(channel);
        }
    }
}
