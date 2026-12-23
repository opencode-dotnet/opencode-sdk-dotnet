using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>Where the server connects to.</summary>
internal sealed record BrowserTunnelTarget([property: JsonPropertyName("host")] string Host, [property: JsonPropertyName("port")] int Port);
