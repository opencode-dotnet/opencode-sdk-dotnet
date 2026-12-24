namespace OpenCode.Sdk.Internal;

/// <summary>The sizes and times of upstream's client multiplexer. The server enforces its own side of most of them.</summary>
internal static class BrowserTunnelLimits
{
    /// <summary>Version, type, stream ID and payload length.</summary>
    public const int HeaderSize = 10;

    /// <summary>The payload of one outgoing data frame: small enough that streams take turns.</summary>
    public const int DataChunk = 16 * 1024;

    public const int MaxPayload = 64 * 1024;

    public const int MaxWindow = 4 * 1024 * 1024;

    /// <summary>What the server may send on one stream before the reader has taken anything.</summary>
    public const int ReceiveWindow = 512 * 1024;

    /// <summary>How much a reader takes before the server gets it back as credit.</summary>
    public const int CreditBatch = ReceiveWindow / 4;

    /// <summary>What all streams together may hold unread.</summary>
    public const int MaxBuffered = 8 * 1024 * 1024;

    public const int MaxStreams = 128;

    public const int MaxOpening = 32;

    public const int MaxHostLength = 253;

    public const int MaxReasonLength = 256;

    /// <summary>How long the server may take for the ticket, and again for the upgrade.</summary>
    public static readonly TimeSpan OpeningTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How long the goodbye waits for a send in front of it: long enough for one that is just ending.</summary>
    public static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(1);

    /// <summary>How much one write call of the older way carries.</summary>
    public const int CallChunk = 64 * 1024;

    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(25);

    public static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(60);
}
