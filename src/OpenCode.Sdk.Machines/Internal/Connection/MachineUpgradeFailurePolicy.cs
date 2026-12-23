using System.Globalization;
using System.Net.WebSockets;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Explains a WebSocket upgrade that the server refused or that never arrived.</summary>
internal sealed class MachineUpgradeFailurePolicy : ITerminalUpgradeFailurePolicy
{
    public string Label => "machine";

    public OpenCodeTransportException Map(WebSocketException exception, int? status, string terminalId) => new(
        status is null
            ? $"The opencode server could not be reached at {terminalId}."
            : $"The opencode server at {terminalId} answered {status.Value.ToString(CultureInfo.InvariantCulture)} instead of a machine link. Is experimental.machines on?",
        exception);
}
