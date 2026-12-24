using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Hands out the same string for a short value that was read before. A lost race only costs one more string.</summary>
internal static class SharedStrings
{
    private const int MaxBytes = 64;
    private static readonly string?[] Recent = new string?[256];

    public static string? Read(ref Utf8JsonReader reader)
    {
        if (reader.HasValueSequence || reader.ValueIsEscaped || reader.ValueSpan.Length is 0 or > MaxBytes)
        {
            return reader.GetString();
        }

        uint hash = 2166136261;
        foreach (var value in reader.ValueSpan)
        {
            hash = (hash ^ value) * 16777619;
        }

        ref var slot = ref Recent[(hash ^ (hash >> 15)) & 255];
        var known = Volatile.Read(ref slot);
        if (known is not null && reader.ValueTextEquals(known))
        {
            return known;
        }

        var read = reader.GetString();
        Volatile.Write(ref slot, read);
        return read;
    }
}
