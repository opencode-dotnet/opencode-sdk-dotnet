using System.Net.WebSockets;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Refuses a WebSocket message above the size of a frame while it still arrives, before anything collects it.</summary>
internal sealed class FrameLimitedWebSocket(ITerminalWebSocket socket) : ITerminalWebSocket
{
    private int _length;

    public WebSocketCloseStatus? CloseStatus => socket.CloseStatus;

    public string? CloseStatusDescription => socket.CloseStatusDescription;

    public async Task<PtyReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        var received = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
        _length += received.Count;
        if (_length > LinkFrame.MaxSize)
        {
            throw new OpenCodeTransportException("The opencode server sent a machine frame that is too long.");
        }

        _length = received.EndOfMessage ? 0 : _length;
        return received;
    }

    public Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, CancellationToken cancellationToken) =>
        socket.SendAsync(buffer, messageType, cancellationToken);

    public Task CloseOutputAsync(CancellationToken cancellationToken) => socket.CloseOutputAsync(cancellationToken);

    public void Dispose() => socket.Dispose();
}
