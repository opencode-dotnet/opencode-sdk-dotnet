using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

internal sealed class JsonElementDictionaryJsonConverter : JsonConverter<IReadOnlyDictionary<string, JsonElement>>
{
    public override IReadOnlyDictionary<string, JsonElement> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        ArgumentNullException.ThrowIfNull(options);
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("A JsonElement dictionary must be an object.");
        }

        var probe = reader;
        if (probe.Read() && probe.TokenType == JsonTokenType.EndObject)
        {
            reader = probe;
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }

        // Each value retains the shared document, bounded by the dictionary's own JSON, to avoid a
        // separate document and copy for every entry.
        var root = JsonElement.ParseValue(ref reader);
        var dictionary = new Dictionary<string, JsonElement>(root.GetPropertyCount(), StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (options.AllowDuplicateProperties)
            {
                dictionary[property.Name] = property.Value;
            }
            else if (!dictionary.TryAdd(property.Name, property.Value))
            {
                throw new JsonException("A JsonElement dictionary contains a duplicate key.");
            }
        }

        return dictionary;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<string, JsonElement> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        writer.WriteStartObject();
        if (value is Dictionary<string, JsonElement> dictionary)
        {
            foreach (var entry in dictionary) // What Read makes: walked as itself, it needs no enumerator on the heap.
            {
                WriteEntry(writer, entry);
            }
        }
        else
        {
            foreach (var entry in value)
            {
                WriteEntry(writer, entry);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteEntry(Utf8JsonWriter writer, KeyValuePair<string, JsonElement> entry)
    {
        writer.WritePropertyName(entry.Key);
        entry.Value.WriteTo(writer);
    }
}
