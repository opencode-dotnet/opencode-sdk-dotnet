using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>The input of the browser plugin's tunnel methods. Each sets the members that it has beside the two IDs.</summary>
internal sealed record BrowserTunnelRpcInput
{
    [JsonPropertyName("sessionID")]
    public required string SessionId { get; init; }

    [JsonPropertyName("connectionID")]
    public required string ConnectionId { get; init; }

    [JsonPropertyName("protocol")]
    public int? Protocol { get; init; }

    [JsonPropertyName("target")]
    public BrowserTunnelTarget? Target { get; init; }

    [JsonPropertyName("tunnelID")]
    public string? TunnelId { get; init; }

    [JsonPropertyName("data")]
    public ReadOnlyMemory<byte>? Data { get; init; }

    [JsonPropertyName("end")]
    public bool? End { get; init; }
}
