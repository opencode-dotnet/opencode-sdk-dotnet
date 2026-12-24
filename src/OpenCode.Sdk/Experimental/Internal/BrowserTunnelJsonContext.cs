using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>The models of the browser plugin's RPC that the tunnel reads and writes itself.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, RespectNullableAnnotations = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BrowserTunnelRpcInput))]
[JsonSerializable(typeof(BrowserTunnelTicket))]
[JsonSerializable(typeof(BrowserTunnelRead))]
[JsonSerializable(typeof(string))]
internal sealed partial class BrowserTunnelJsonContext : JsonSerializerContext;
