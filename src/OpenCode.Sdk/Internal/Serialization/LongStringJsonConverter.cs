#if !NET
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Writes a request's long strings in pieces. To escape one, the JSON writer borrows six times its length, and .NET Framework's shared pool
/// lends at most 1,048,576 characters. Optional strings and strings inside unions have converters of their own and do not come here.
/// </summary>
internal sealed class LongStringJsonConverter : JsonConverter<string>
{
    private static readonly JsonSerializerOptions Options = new OpenCodeJsonContext(
        new JsonSerializerOptions(OpenCodeJsonContext.Default.Options) { TypeInfoResolver = null, Converters = { new LongStringJsonConverter() } }).Options;

    public static JsonTypeInfo ForRequest(JsonTypeInfo typeInfo) =>
        ReferenceEquals(typeInfo.Options, OpenCodeJsonContext.Default.Options) ? Options.GetTypeInfo(typeInfo.Type) : typeInfo;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => JsonStringPieces.Write(writer, value);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);
}
#endif
