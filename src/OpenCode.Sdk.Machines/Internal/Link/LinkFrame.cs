namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// The frame layout of protocol 3 (upstream <c>core/src/machine/frames.ts</c>): one byte that says whether the message
/// goes on, then a piece of the message. Every piece but the last has the full size.
/// </summary>
internal static class LinkFrame
{
    public const byte Final = 0;
    public const byte More = 1;

    /// <summary>The largest encrypted frame, which is Noise's largest message.</summary>
    public const int MaxSize = 65_535;

    /// <summary>The largest decrypted frame.</summary>
    public const int MaxPlaintextSize = MaxSize - AesGcmKey.TagSize;

    public const int PieceSize = MaxPlaintextSize - 1;

    /// <summary>The largest message either side sends or accepts, 160 MiB.</summary>
    public const int MaxMessageSize = 160 * 1024 * 1024;
}
