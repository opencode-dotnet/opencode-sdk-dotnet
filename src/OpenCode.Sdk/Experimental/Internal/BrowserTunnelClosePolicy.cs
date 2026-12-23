using System.Globalization;
using System.Net.WebSockets;

namespace OpenCode.Sdk.Internal;

/// <summary>Reads every close by the server as a failure: only the application ends a tunnel without one.</summary>
internal sealed class BrowserTunnelClosePolicy : ITerminalClosePolicy
{
    public OpenCodeTransportException Map(WebSocketCloseStatus? status, string? description) =>
        new($"The opencode browser tunnel closed with code {((int?)status)?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} ({description}).");
}
