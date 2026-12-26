using System.Net.WebSockets;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Takes encrypted frames off the socket, and limits what waits to be read, because the queue behind it does not.</summary>
internal sealed class MachineFrameDecoder : ITerminalFrameDecoder<byte[]>
{
    /// <summary>What a frame counts at least, so that very many small ones reach the limit too.</summary>
    private const int MinWaiting = 1_024;

    private long _waiting;

    public byte[] Decode(WebSocketMessageType messageType, byte[] payload, int count)
    {
        if (messageType is not WebSocketMessageType.Binary)
        {
            throw new OpenCodeTransportException("The opencode server sent text on a machine link.");
        }

        // Whoever carries the connection can send these without a key. No frame of the link is this short.
        if (count <= AesGcmKey.TagSize)
        {
            throw new OpenCodeTransportException("The opencode server sent a machine frame that is too short.");
        }

        if (Interlocked.Add(ref _waiting, Math.Max(MinWaiting, count)) > LinkFrame.MaxMessageSize)
        {
            throw new OpenCodeTransportException("The opencode server sent more to the machine than it could take.");
        }

        return payload.AsSpan(0, count).ToArray();
    }

    /// <summary>Says that a frame has left the queue.</summary>
    public void Taken(int count) => Interlocked.Add(ref _waiting, -Math.Max(MinWaiting, count));
}
