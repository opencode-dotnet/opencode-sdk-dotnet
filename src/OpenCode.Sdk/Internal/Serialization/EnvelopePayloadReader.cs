using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Reads the payload out of a success envelope, without materializing the envelope around it.</summary>
internal static class EnvelopePayloadReader
{
    /// <summary>
    /// Reads the payload member of a UTF-8 envelope. A body that this reader refuses gives <see langword="null"/>:
    /// the caller then reads it through the envelope's metadata, which owns every refusal and its message.
    /// An empty name says that the body is the payload itself. A payload without a generated reader takes its metadata.
    /// </summary>
    internal static TPayload? ReadOrNull<TPayload>(ReadOnlySpan<byte> utf8Body, ReadOnlySpan<byte> payloadName, UnionVariantRead<TPayload>? read = null)
        where TPayload : class
    {
        try
        {
            var reader = new Utf8JsonReader(utf8Body);
            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return null;
            }

            read ??= static (ref reader, options) => UnionMemberReader.Read<TPayload>(ref reader, options)!; // Never called for a JSON null.
            var payload = payloadName.IsEmpty ? read(ref reader, OpenCodeJsonContext.Default.Options) : null;
            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                if (!reader.ValueTextEquals(payloadName))
                {
                    UnionMemberReader.Skip(ref reader);
                    continue;
                }

                if (!reader.Read() || reader.TokenType is JsonTokenType.Null)
                {
                    return null;
                }

                payload = read(ref reader, OpenCodeJsonContext.Default.Options);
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
