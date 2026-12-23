using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>What the browser plugin's <c>tunnel.ticket</c> answers. A class, so that nothing prints the ticket.</summary>
internal sealed class BrowserTunnelTicket
{
    [JsonPropertyName("ticket")]
    public required string Ticket { get; init; }

    [JsonPropertyName("protocol")]
    public required int Protocol { get; init; }

    [JsonPropertyName("path")]
    public required string Path { get; init; }
}
