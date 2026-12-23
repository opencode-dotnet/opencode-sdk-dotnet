namespace OpenCode.Sdk.Internal;

/// <summary>One decoded frame. Only the members its type carries are set.</summary>
internal sealed class BrowserTunnelFrame
{
    public required BrowserTunnelFrameType Type { get; init; }

    public uint StreamId { get; init; }

    /// <summary>Gets the first window of an opened stream, or the credit of an update.</summary>
    public int Window { get; init; }

    /// <summary>Gets the bytes of a data frame in a rented array, which the receiver returns.</summary>
    public ArraySegment<byte> Data { get; init; }

    public ulong Token { get; init; }

    /// <summary>Gets why a stream or the tunnel ends, or what is wrong with a malformed message.</summary>
    public string Reason { get; init; } = string.Empty;
}
