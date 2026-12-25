using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Reads a list or a dictionary whose items have a generated reader. As on the metadata path, a null item stays, and the last value of a repeated key wins.</summary>
internal static class RecordCollectionReader
{
    internal static IReadOnlyList<T> List<T>(ref Utf8JsonReader reader, JsonSerializerOptions options, UnionVariantRead<T> read)
    {
        var items = reader.TokenType is JsonTokenType.StartArray ? new List<T>() : throw new JsonException("The list cannot be materialized.");
        while (Next(ref reader) is not JsonTokenType.EndArray)
        {
            items.Add(reader.TokenType is JsonTokenType.Null ? default! : read(ref reader, options));
        }

        return items;
    }

    internal static IReadOnlyDictionary<string, T> Dictionary<T>(ref Utf8JsonReader reader, JsonSerializerOptions options, UnionVariantRead<T> read)
    {
        var items = reader.TokenType is JsonTokenType.StartObject ? new Dictionary<string, T>(StringComparer.Ordinal) : throw new JsonException("The dictionary cannot be materialized.");
        while (Next(ref reader) is not JsonTokenType.EndObject)
        {
            var key = reader.GetString()!;
            items[key] = Next(ref reader) is JsonTokenType.Null ? default! : read(ref reader, options);
        }

        return items;
    }

    private static JsonTokenType Next(ref Utf8JsonReader reader) =>
        reader.Read() ? reader.TokenType : throw new JsonException("The collection ended before its closing token.");
}
