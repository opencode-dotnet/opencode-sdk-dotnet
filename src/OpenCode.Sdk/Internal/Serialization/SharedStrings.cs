using System.Buffers.Binary;
using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The short strings of one connection's recent events, or of one large answer: a session, folder or model that comes again is
/// the same string, not a new one. A string has one of 128 places and a newcomer takes it over, so a table holds at most 128
/// strings of 64 characters.
/// </summary>
internal sealed class SharedStrings
{
    private const ulong Mixer = 0x9E3779B97F4A7C15;
    private string?[]? _places;

    /// <summary>Gets or sets the table of the read that runs on this thread: the generated readers are static, and other reads have none.</summary>
    [field: ThreadStatic]
    public static SharedStrings? Reading { get; set; }

    public static string? Read(ref Utf8JsonReader reader)
    {
        // Any other token's bytes can spell a known text too. An event's own ID never comes again and would only push the others out.
        if (Reading is not { } table || reader.TokenType is not JsonTokenType.String || reader.ValueIsEscaped
            || reader.ValueSpan is not { Length: > 0 and <= 64 } value || value.StartsWith("evt_"u8))
        {
            return reader.GetString();
        }

        ref var place = ref (table._places ??= new string?[128])[PlaceOf(value)];
        var known = place;
        if (known is null || !IsSame(value, known))
        {
            place = known = reader.GetString();
        }

        return known;
    }

    /// <summary>Compares ASCII only: beyond it one byte is no character, and an equal length would prove nothing.</summary>
    private static bool IsSame(ReadOnlySpan<byte> value, string known)
    {
#if NET
        return System.Text.Ascii.Equals(value, known);
#else
        var bits = value.Length == known.Length ? 0 : 0x80;
        for (var index = 0; index < value.Length && bits < 0x80; index++)
        {
            bits |= value[index] == known[index] ? value[index] : 0x80;
        }

        return bits < 0x80;
#endif
    }

    /// <summary>Takes in the length, the last eight bytes and eight from the middle, where IDs differ. A clash costs one new string.</summary>
    private static int PlaceOf(scoped ReadOnlySpan<byte> value)
    {
        var hash = (ulong)value.Length;
        Span<byte> shortValue = stackalloc byte[8];
        if (value.Length < 8)
        {
            shortValue.Clear();
            value.CopyTo(shortValue);
            value = shortValue;
        }

        hash = (hash ^ BinaryPrimitives.ReadUInt64LittleEndian(value[^8..])) * Mixer;
        hash = (hash ^ (hash >> 32) ^ BinaryPrimitives.ReadUInt64LittleEndian(value[((value.Length - 8) / 2)..])) * Mixer;
        return (int)(((hash ^ (hash >> 32)) * Mixer) >> 57);
    }
}
