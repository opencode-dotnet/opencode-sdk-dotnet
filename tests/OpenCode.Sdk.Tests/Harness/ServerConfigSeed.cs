using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>Seeds owned servers without probing local model services or starting the developer's Claude program, including when adding the RPC plugin.</summary>
internal sealed class ServerConfigSeed
{
    private static readonly JsonSerializerOptions NodeValueOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private readonly JsonObject _root = JsonNode.Parse(new FixtureLoader().LoadJson("owned-server.json"))!.AsObject();

    internal ServerConfigSeed WithPluginDirectory(string pluginDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginDirectory);

        _root["plugins"]!.AsArray().Add(JsonSerializer.SerializeToNode(pluginDirectory, NodeValueOptions));
        return this;
    }

    internal ServerConfigSeed WithBrowserTunnel(bool offered)
    {
        _root["experimental"] = new JsonObject { ["browser_stream_tunnel"] = offered };
        return this;
    }

    internal string Render() => _root.ToJsonString();
}
