using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>The two models of the browser plugin's RPC that the tunnel reads and writes itself.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(BrowserTunnelTicketRequest))]
[JsonSerializable(typeof(BrowserTunnelTicket))]
internal sealed partial class BrowserTunnelJsonContext : JsonSerializerContext;
