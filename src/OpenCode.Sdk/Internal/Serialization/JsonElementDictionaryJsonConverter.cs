using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Internal;

/// <summary>Reads an open JSON object as a map that nobody can change, whatever they cast it to.</summary>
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
            return SmallJsonMap.Empty;
        }

        // Each value retains the shared document, bounded by the map's own JSON, to avoid a
        // separate document and copy for every entry.
        var root = JsonElement.ParseValue(ref reader);
        var count = root.GetPropertyCount();
        if (count <= SmallJsonMap.MaxCount && ReadSmall(root, count) is { } small)
        {
            return small;
        }

        var dictionary = new Dictionary<string, JsonElement>(count, StringComparer.Ordinal);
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

        return new ReadOnlyDictionary<string, JsonElement>(dictionary);
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<string, JsonElement> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        writer.WriteStartObject();
        if (value is SmallJsonMap map) // Walked as itself, this one and a dictionary need no enumerator on the heap.
        {
            foreach (var entry in map.Entries)
            {
                WriteEntry(writer, entry);
            }
        }
        else if (value is Dictionary<string, JsonElement> dictionary)
        {
            foreach (var entry in dictionary)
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

    /// <summary>Returns null when a key repeats: that is rare, and a dictionary knows what to do.</summary>
    private static SmallJsonMap? ReadSmall(JsonElement root, int count)
    {
        var entries = new KeyValuePair<string, JsonElement>[count];
        var map = new SmallJsonMap(entries);
        var used = 0;
        foreach (var property in root.EnumerateObject())
        {
            var name = property.Name;
            if (map.ContainsKey(name))
            {
                return null;
            }

            entries[used++] = new KeyValuePair<string, JsonElement>(name, property.Value);
        }

        return map;
    }

    private static void WriteEntry(Utf8JsonWriter writer, KeyValuePair<string, JsonElement> entry)
    {
        writer.WritePropertyName(entry.Key);
        entry.Value.WriteTo(writer);
    }
}
