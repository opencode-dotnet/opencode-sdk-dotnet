namespace OpenCode.Sdk.Internal;

/// <summary>What the stream of a caller needs from either way.</summary>
internal interface IBrowserTunnelChannel
{
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken);

    public Task CompleteWritesAsync(CancellationToken cancellationToken);

    /// <summary>Gives the connection up and reports <paramref name="reason"/> to every later call.</summary>
    public void Abandon(Exception reason);
}
