using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Writes a long string in pieces: the JSON writer reserves room for six times its length at once.</summary>
internal static class JsonStringPieces
{
    private const int PieceCharacters = 4096;

    public static void Write(Utf8JsonWriter writer, string? value)
    {
        if (value is null || value.Length <= PieceCharacters)
        {
            writer.WriteStringValue(value);
            return;
        }

        var rest = value.AsSpan();
        for (; rest.Length > PieceCharacters; rest = rest[PieceCharacters..])
        {
            writer.WriteStringValueSegment(rest[..PieceCharacters], isFinalSegment: false);
        }

        writer.WriteStringValueSegment(rest, isFinalSegment: true);
    }
}
