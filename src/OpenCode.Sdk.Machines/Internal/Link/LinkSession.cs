using System.Security.Cryptography;
using System.Text;
using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>What a finished handshake leaves: one cipher for each direction, and the machine's name on the server.</summary>
internal sealed class LinkSession : IDisposable
{
    private const int MaxNameLength = 63;

    /// <summary>Initializes both directions and wipes the keys.</summary>
    public LinkSession(LinkKeys keys)
    {
        Send = new LinkCipher(keys.First);
        Receive = new LinkCipher(keys.Second);
        Secret.Wipe(keys.First);
        Secret.Wipe(keys.Second);
    }

    public LinkCipher Send { get; }

    public LinkCipher Receive { get; }

    public string MachineName { get; private set; } = string.Empty;

    /// <summary>Reads the server's first message, which carries the machine's name.</summary>
    /// <exception cref="OpenCodeTransportException">The message is not authentic, or not a name.</exception>
    public void ReadWelcome(ArraySegment<byte> message)
    {
        if (message.Count is < AesGcmKey.TagSize or > MaxNameLength + AesGcmKey.TagSize)
        {
            throw LinkRefusal.Create();
        }

        var name = new byte[message.Count - AesGcmKey.TagSize];
        try
        {
            _ = Receive.Decrypt([], message, name);
        }
        catch (CryptographicException exception)
        {
            throw LinkRefusal.Create(exception);
        }

        MachineName = IsMachineName(name) ? Encoding.ASCII.GetString(name) : throw LinkRefusal.Create();
    }

    /// <summary>Ends both directions for good, after a message that cannot be trusted.</summary>
    public void End()
    {
        Send.End();
        Receive.End();
    }

    public void Dispose()
    {
        Send.Dispose();
        Receive.Dispose();
    }

    /// <summary>Upstream's rule: a small letter, then 1 to 62 small letters, digits or hyphens, and not "local".</summary>
    private static bool IsMachineName(byte[] name) =>
        name.Length is >= 2 and <= MaxNameLength
        && name[0] is >= (byte)'a' and <= (byte)'z'
        && Array.TrueForAll(name, static value => value is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'-')
        && !name.AsSpan().SequenceEqual("local"u8);
}
