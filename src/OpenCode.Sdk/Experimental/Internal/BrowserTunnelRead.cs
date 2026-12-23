using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>What the browser plugin's <c>tunnel.read</c> answers.</summary>
internal sealed record BrowserTunnelRead([property: JsonPropertyName("data")] byte[] Data, [property: JsonPropertyName("eof")] bool Eof);
