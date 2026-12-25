using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>Reads the price of a model through the metadata alone, where the SDK's converter calls its generated readers.</summary>
internal sealed class PriceMetadataOracle : JsonConverter<ConfigModelPricing>
{
    public override ConfigModelPricing Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType is JsonTokenType.StartArray
            ? ConfigModelPricing.FromConfigModelCostList(JsonSerializer.Deserialize(ref reader, OpenCodeJsonContext.Default.IReadOnlyListConfigModelCost)!)
            : ConfigModelPricing.FromConfigModelCost(JsonSerializer.Deserialize(ref reader, OpenCodeJsonContext.Default.ConfigModelCost)!);

    public override void Write(Utf8JsonWriter writer, ConfigModelPricing value, JsonSerializerOptions options) =>
        new ConfigModelPricingJsonConverter().Write(writer, value, options);
}
