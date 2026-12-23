using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// The content of a join string (upstream <c>core/src/machine/join.ts</c>). A class, not a record: a record's text would
/// carry its members, and the secret lets anyone join in the machine's place.
/// </summary>
internal sealed class JoinInvitation
{
    private const string Prefix = "ocjoin_";
    private const int MaxLength = 4_096;
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    private JoinInvitation(byte[] serverKey, byte[] secret, IReadOnlyList<Uri> addresses)
    {
        ServerKey = serverKey;
        Secret = secret;
        Addresses = addresses;
    }

    public byte[] ServerKey { get; }

    public byte[] Secret { get; }

    /// <summary>
    /// Gets the server's web addresses in the string's order: the server itself, or as opencode's CLI writes them, the link
    /// below it as a WebSocket address. Ways to connect that are not addresses are left out.
    /// </summary>
    public IReadOnlyList<Uri> Addresses { get; }

    /// <summary>Reads a join string. The caller's refusal must not repeat the text.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out JoinInvitation? invitation)
    {
        invitation = null;
        if (text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var json = Decode(text[Prefix.Length..]);
        if (json is null)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            invitation = Read(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: the text is valid JSON, but one of its strings is not valid Unicode.
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }

        return invitation is not null;
    }

    private static JoinInvitation? Read(JsonElement root)
    {
        if (root.ValueKind is not JsonValueKind.Object
            || !root.TryGetProperty("v", out var version) || version.ValueKind is not JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number is not 1
            || !root.TryGetProperty("expires", out var expires) || expires.ValueKind is not JsonValueKind.Number
            || !expires.TryGetInt64(out var time) || time is < 0 or > MaxSafeInteger
            || !root.TryGetProperty("reach", out var reach) || reach.ValueKind is not JsonValueKind.Array
            || ReadKey(root, "home") is not { } serverKey
            || ReadKey(root, "secret") is not { } secret)
        {
            return null;
        }

        return new JoinInvitation(serverKey, secret, [.. reach.EnumerateArray().Select(ReadAddress).OfType<Uri>()]);
    }

    private static byte[]? ReadKey(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
        && Decode(value.GetString()!) is { Length: LinkKeyPair.KeySize } key
            ? key
            : null;

    private static Uri? ReadAddress(JsonElement entry) =>
        entry.ValueKind is JsonValueKind.Object
        && entry.TryGetProperty("type", out var type) && type.ValueKind is JsonValueKind.String && type.ValueEquals("url")
        && entry.TryGetProperty("url", out var url) && url.ValueKind is JsonValueKind.String
        && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address)
        && address.Scheme is "http" or "https" or "ws" or "wss"
            ? address
            : null;

    /// <summary>Decodes canonical base64url only: the decoder also takes white space and padding, the server does not.</summary>
    private static byte[]? Decode(string text)
    {
        try
        {
            var bytes = Base64Url.DecodeFromChars(text.AsSpan());
            return string.Equals(Base64Url.EncodeToString(bytes), text, StringComparison.Ordinal) ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
