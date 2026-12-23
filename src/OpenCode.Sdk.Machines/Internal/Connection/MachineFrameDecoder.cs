using System.Net.WebSockets;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Takes encrypted frames off the socket, and limits what waits to be read, because the queue behind it does not.</summary>
internal sealed class MachineFrameDecoder : ITerminalFrameDecoder<byte[]>
{
    private long _waiting;

    public byte[] Decode(WebSocketMessageType messageType, byte[] payload, int count)
    {
        if (messageType is not WebSocketMessageType.Binary)
        {
            throw new OpenCodeTransportException("The opencode server sent text on a machine link.");
        }

        if (Interlocked.Add(ref _waiting, count) > LinkFrame.MaxMessageSize)
        {
            throw new OpenCodeTransportException("The opencode server sent more to the machine than it could take.");
        }

        return payload.AsSpan(0, count).ToArray();
    }

    /// <summary>Says that a frame has left the queue.</summary>
    public void Taken(int count) => Interlocked.Add(ref _waiting, -count);
}
