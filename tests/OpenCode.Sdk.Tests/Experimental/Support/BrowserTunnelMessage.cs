using System.Buffers.Binary;

namespace OpenCode.Sdk.Tests.Experimental.Support;

/// <summary>A tunnel message by the numbers of the wire, read and written without the product's code.</summary>
internal sealed record BrowserTunnelMessage(byte Type, uint StreamId, byte[] Payload)
{
    public const byte Open = 1;
    public const byte Opened = 2;
    public const byte Data = 3;
    public const byte WindowUpdate = 4;
    public const byte Finish = 5;
    public const byte Reset = 6;
    public const byte Ping = 7;
    public const byte Pong = 8;
    public const byte GoAway = 9;

    public int Number => BinaryPrimitives.ReadInt32BigEndian(Payload);

    public int Code => BinaryPrimitives.ReadUInt16BigEndian(Payload);

    public static BrowserTunnelMessage Parse(byte[] message) =>
        new(message[1], BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(2)), [.. message.Skip(10)]);

    public byte[] ToBytes()
    {
        var message = new byte[10 + Payload.Length];
        message[0] = 1;
        message[1] = Type;
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(2), StreamId);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(6), Payload.Length);
        Payload.CopyTo(message, 10);
        return message;
    }
}
