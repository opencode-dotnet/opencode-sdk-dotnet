using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Reads the payload out of a success envelope, without materializing the envelope around it.</summary>
internal static class EnvelopePayloadReader
{
    /// <summary>
    /// Reads the payload member of a UTF-8 envelope. A body that this reader refuses gives <see langword="null"/>:
    /// the caller then reads it through the envelope's metadata, which owns every refusal and its message.
    /// </summary>
    internal static TPayload? ReadOrNull<TPayload>(ReadOnlySpan<byte> utf8Body, ReadOnlySpan<byte> payloadName)
        where TPayload : class
    {
        try
        {
            var reader = new Utf8JsonReader(utf8Body);
            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return null;
            }

            TPayload? payload = null;
            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var isPayload = reader.ValueTextEquals(payloadName);
                if (!reader.Read() || (isPayload && reader.TokenType is JsonTokenType.Null))
                {
                    return null;
                }

                if (isPayload)
                {
                    payload = UnionMemberReader.Read<TPayload>(ref reader, OpenCodeJsonContext.Default.Options);
                }
                else
                {
                    reader.Skip();
                }
            }

            // Reading on after the envelope refuses anything but white space.
            return reader.Read() ? null : payload;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            return null;
        }
    }
}
