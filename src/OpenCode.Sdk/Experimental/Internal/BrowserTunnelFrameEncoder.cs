using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace OpenCode.Sdk.Internal;

/// <summary>Writes each frame a client sends into an array rented from the pool the socket returns it to.</summary>
internal sealed class BrowserTunnelFrameEncoder(ArrayPool<byte> pool)
{
    private const int WindowSize = sizeof(int);

    public ArraySegment<byte> Open(uint streamId, string host, int port)
    {
        var frame = Start(BrowserTunnelFrameType.Open, streamId, sizeof(ushort) + WindowSize + host.Length);
        var payload = Payload(frame);
        BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort)port);
        BinaryPrimitives.WriteInt32BigEndian(payload[sizeof(ushort)..], BrowserTunnelLimits.ReceiveWindow);
        _ = Encoding.ASCII.GetBytes(host, 0, host.Length, frame.Array!, BrowserTunnelLimits.HeaderSize + sizeof(ushort) + WindowSize);
        return frame;
    }

    public ArraySegment<byte> Data(uint streamId, ReadOnlySpan<byte> data)
    {
        var frame = Start(BrowserTunnelFrameType.Data, streamId, data.Length);
        data.CopyTo(Payload(frame));
        return frame;
    }

    public ArraySegment<byte> WindowUpdate(uint streamId, int credit)
    {
        var frame = Start(BrowserTunnelFrameType.WindowUpdate, streamId, WindowSize);
        BinaryPrimitives.WriteInt32BigEndian(Payload(frame), credit);
        return frame;
    }

    public ArraySegment<byte> Finish(uint streamId) => Start(BrowserTunnelFrameType.Finish, streamId, payloadLength: 0);

    public ArraySegment<byte> Reset(uint streamId, BrowserTunnelResetCode code)
    {
        var frame = Start(BrowserTunnelFrameType.Reset, streamId, sizeof(ushort));
        BinaryPrimitives.WriteUInt16BigEndian(Payload(frame), (ushort)code);
        return frame;
    }

    public ArraySegment<byte> GoAway(BrowserTunnelResetCode code, string reason)
    {
        var frame = Start(BrowserTunnelFrameType.GoAway, streamId: 0, sizeof(ushort) + reason.Length);
        BinaryPrimitives.WriteUInt16BigEndian(Payload(frame), (ushort)code);
        _ = Encoding.ASCII.GetBytes(reason, 0, reason.Length, frame.Array!, BrowserTunnelLimits.HeaderSize + sizeof(ushort));
        return frame;
    }

    public ArraySegment<byte> Heartbeat(BrowserTunnelFrameType type, ulong token)
    {
        var frame = Start(type, streamId: 0, sizeof(ulong));
        BinaryPrimitives.WriteUInt64BigEndian(Payload(frame), token);
        return frame;
    }

    private ArraySegment<byte> Start(BrowserTunnelFrameType type, uint streamId, int payloadLength)
    {
        var length = BrowserTunnelLimits.HeaderSize + payloadLength;
        var array = pool.Rent(length);
        array[0] = BrowserTunnelFrameDecoder.Version;
        array[1] = (byte)type;
        BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(2), streamId);
        BinaryPrimitives.WriteInt32BigEndian(array.AsSpan(6), payloadLength);
        return new ArraySegment<byte>(array, 0, length);
    }

    private static Span<byte> Payload(ArraySegment<byte> frame) => frame.AsSpan(BrowserTunnelLimits.HeaderSize);
}
