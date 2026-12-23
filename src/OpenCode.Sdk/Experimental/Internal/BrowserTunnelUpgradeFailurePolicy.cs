using System.Globalization;
using System.Net.WebSockets;

namespace OpenCode.Sdk.Internal;

/// <summary>Names why the server refused the upgrade. It answers with a bare status, so the text says what to check.</summary>
internal sealed class BrowserTunnelUpgradeFailurePolicy : ITerminalUpgradeFailurePolicy
{
    public string Label => "browser tunnel";

    public OpenCodeTransportException Map(WebSocketException exception, int? status, string terminalId) =>
        new($"The opencode browser tunnel for session '{terminalId}' could not be opened" + status switch
        {
            null => ", and no HTTP status is known. Check the server, the credentials, and that the browser is still attached.",
            400 or 401 or 403 => $": the answer was HTTP {Text(status.Value)}. Check that the browser is still attached, and then the credentials.",
            _ => $": the answer was HTTP {Text(status.Value)}. Check the server, and that a proxy in front of it lets WebSockets through.",
        }, exception);

    private static string Text(int status) => status.ToString(CultureInfo.InvariantCulture);
}
