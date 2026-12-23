using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>The input of the browser plugin's <c>tunnel.ticket</c>.</summary>
internal sealed class BrowserTunnelTicketRequest
{
    [JsonPropertyName("sessionID")]
    public required string SessionId { get; init; }

    [JsonPropertyName("connectionID")]
    public required string ConnectionId { get; init; }

    [JsonPropertyName("protocol")]
    public int Protocol { get; } = BrowserTunnelFrameDecoder.Version;
}
