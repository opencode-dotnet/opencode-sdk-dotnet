using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk;

/// <summary>Reads and writes the <see cref="Optional{T}"/> members of the SDK's models, also inside an application's own <see cref="JsonSerializerContext"/>. The members name it themselves; an application never has to.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OptionalJsonConverter : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) => OptionalConverters.Create(typeToConvert) is not null;

    /// <inheritdoc />
    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) => OptionalConverters.Create(typeToConvert);
}
