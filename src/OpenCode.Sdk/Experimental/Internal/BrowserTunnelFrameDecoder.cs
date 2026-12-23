using System.Buffers;
using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Reads one WebSocket message as the frame it carries, with upstream's checks. What breaks the protocol
/// becomes a <see cref="BrowserTunnelFrameType.Malformed"/> frame, because the tunnel still has to tell the
/// server why it ends.
/// </summary>
internal sealed class BrowserTunnelFrameDecoder(ArrayPool<byte> pool) : ITerminalFrameDecoder<BrowserTunnelFrame>
{
    public const byte Version = 1;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public BrowserTunnelFrame Decode(WebSocketMessageType messageType, byte[] payload, int count)
    {
        if (messageType is not WebSocketMessageType.Binary)
        {
            return Malformed("Server sent text frame on binary browser stream tunnel.");
        }

        var message = payload.AsSpan(0, count);
        if (count < BrowserTunnelLimits.HeaderSize)
        {
            return Malformed("Frame too short.");
        }

        if (message[0] is not Version)
        {
            return Malformed("Unsupported stream protocol version.");
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(message[6..]);
        if (length > BrowserTunnelLimits.MaxPayload || length != count - BrowserTunnelLimits.HeaderSize)
        {
            return Malformed("Invalid frame length.");
        }

        var type = (BrowserTunnelFrameType)message[1];
        var streamId = BinaryPrimitives.ReadUInt32BigEndian(message[2..]);
        if ((type is BrowserTunnelFrameType.Ping or BrowserTunnelFrameType.Pong or BrowserTunnelFrameType.GoAway) != (streamId is 0))
        {
            return Malformed("Invalid stream ID.");
        }

        return Read(type, streamId, message[BrowserTunnelLimits.HeaderSize..]);
    }

    private BrowserTunnelFrame Read(BrowserTunnelFrameType type, uint streamId, ReadOnlySpan<byte> payload) => type switch
    {
        BrowserTunnelFrameType.Opened or BrowserTunnelFrameType.WindowUpdate => ReadWindow(type, streamId, payload),
        BrowserTunnelFrameType.Data when payload.Length > 0 => new BrowserTunnelFrame { Type = type, StreamId = streamId, Data = Rent(payload) },
        BrowserTunnelFrameType.Finish when payload.IsEmpty => new BrowserTunnelFrame { Type = type, StreamId = streamId },
        BrowserTunnelFrameType.Reset or BrowserTunnelFrameType.GoAway => ReadReason(type, streamId, payload),
        BrowserTunnelFrameType.Ping or BrowserTunnelFrameType.Pong when payload.Length is sizeof(ulong) =>
            new BrowserTunnelFrame { Type = type, Token = BinaryPrimitives.ReadUInt64BigEndian(payload) },
        BrowserTunnelFrameType.Open => Malformed("Server may not send OPEN frames."),
        BrowserTunnelFrameType.Malformed or _ => Malformed("Unknown frame type or invalid payload length."),
    };

    private static BrowserTunnelFrame ReadWindow(BrowserTunnelFrameType type, uint streamId, ReadOnlySpan<byte> payload)
    {
        var window = payload.Length is sizeof(int) ? BinaryPrimitives.ReadInt32BigEndian(payload) : 0;
        return window is < 1 or > BrowserTunnelLimits.MaxWindow
            ? Malformed("Invalid window or credit size.")
            : new BrowserTunnelFrame { Type = type, StreamId = streamId, Window = window };
    }

    private static BrowserTunnelFrame ReadReason(BrowserTunnelFrameType type, uint streamId, ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < sizeof(ushort) or > sizeof(ushort) + BrowserTunnelLimits.MaxReasonLength)
        {
            return Malformed("Invalid reason length.");
        }

        try
        {
            var reason = StrictUtf8.GetString(payload[sizeof(ushort)..]);
            var code = (BrowserTunnelResetCode)BinaryPrimitives.ReadUInt16BigEndian(payload);
            if (reason.Length is 0)
            {
                reason = type is BrowserTunnelFrameType.GoAway ? "Browser tunnel closed by server." : Describe(code);
            }

            return new BrowserTunnelFrame { Type = type, StreamId = streamId, Reason = reason };
        }
        catch (DecoderFallbackException)
        {
            return Malformed("Frame contains invalid UTF-8.");
        }
    }

    private static string Describe(BrowserTunnelResetCode code) => code switch
    {
        BrowserTunnelResetCode.Cancelled => "Browser tunnel stream was cancelled.",
        BrowserTunnelResetCode.ConnectFailed => "Browser tunnel could not connect to the target.",
        BrowserTunnelResetCode.PolicyDenied => "Target address is blocked by browser egress policy.",
        BrowserTunnelResetCode.LimitExceeded => "Browser tunnel resource limit exceeded.",
        BrowserTunnelResetCode.ProtocolError => "Browser tunnel protocol error.",
        BrowserTunnelResetCode.AttachmentClosed => "Browser attachment was closed.",
        BrowserTunnelResetCode.InternalError or _ => "Browser tunnel target socket error.",
    };

    private static BrowserTunnelFrame Malformed(string reason) => new() { Type = BrowserTunnelFrameType.Malformed, Reason = reason };

    private ArraySegment<byte> Rent(ReadOnlySpan<byte> payload)
    {
        var array = pool.Rent(payload.Length);
        payload.CopyTo(array);
        return new ArraySegment<byte>(array, 0, payload.Length);
    }
}
