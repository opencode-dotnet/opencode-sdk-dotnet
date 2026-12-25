using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk;

/// <summary>Reads and writes the SDK's models, also inside an application's own <see cref="JsonSerializerContext"/>. The models name it themselves; an application never has to.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OpenCodeJsonConverter : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert.IsDefined(typeof(ModelConverterAttribute), inherit: false);
    }

    /// <inheritdoc />
    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert.GetCustomAttribute<ModelConverterAttribute>(inherit: false) is { } model
            ? (JsonConverter?)Activator.CreateInstance(model.ConverterType)
            : null;
    }
}
