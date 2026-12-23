using System.Globalization;
using System.Net.WebSockets;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Reads every close by the server as a failure: only the application ends a machine without one.</summary>
internal sealed class MachineClosePolicy : ITerminalClosePolicy
{
    public OpenCodeTransportException Map(WebSocketCloseStatus? status, string? description) =>
        new($"The opencode server closed the machine link with code {((int?)status)?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}. It gives no reason.");
}
