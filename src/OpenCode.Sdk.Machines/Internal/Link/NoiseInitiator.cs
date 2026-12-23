using System.Security.Cryptography;
using System.Text;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// The connecting side of <c>Noise_XX_25519_AESGCM_SHA256</c>, revision 34 of the Noise Protocol Framework: message 1
/// and 3 are written, message 2 is read, in that order. The names follow that text.
/// </summary>
internal sealed class NoiseInitiator : IDisposable
{
    private const int SealedKeySize = LinkKeyPair.KeySize + AesGcmKey.TagSize;

    private static readonly byte[] ProtocolName = Encoding.ASCII.GetBytes("Noise_XX_25519_AESGCM_SHA256");

    private readonly LinkKeyPair _static;
    private readonly LinkKeyPair _ephemeral;
    private byte[] _chainingKey;
    private byte[] _remoteEphemeral = [];
    private LinkCipher? _cipher;

    /// <summary>Initializes a handshake with two private keys, which it owns and wipes.</summary>
    public NoiseInitiator(byte[] prologue, byte[] staticKey, byte[] ephemeralKey)
    {
        _static = new LinkKeyPair(staticKey);
        _ephemeral = new LinkKeyPair(ephemeralKey);

        // The name is shorter than a hash, so it is padded with zeros instead of hashed.
        Hash = new byte[LinkHash.HashSize];
        ProtocolName.CopyTo(Hash, 0);
        _chainingKey = [.. Hash];
        MixHash(prologue);
    }

    /// <summary>Gets the hash of everything both sides have seen so far.</summary>
    public byte[] Hash { get; private set; }

    /// <summary>Gets this side's static key for the connection.</summary>
    public byte[] LocalStatic => _static.PublicKey;

    /// <summary>Gets the peer's static key, once message 2 carried it.</summary>
    public byte[] RemoteStatic { get; private set; } = [];

    /// <summary>Writes message 1: the ephemeral key, and an empty payload in the clear.</summary>
    public byte[] WriteFirst()
    {
        MixHash(_ephemeral.PublicKey);
        MixHash([]);
        return _ephemeral.PublicKey;
    }

    /// <summary>Reads message 2, whose length the caller has checked, and returns its payload.</summary>
    public byte[] ReadSecond(ArraySegment<byte> message)
    {
        var bytes = message.AsSpan();
        _remoteEphemeral = bytes[..LinkKeyPair.KeySize].ToArray();
        MixHash(_remoteEphemeral);
        MixKey(_ephemeral.Agree(_remoteEphemeral));
        RemoteStatic = Open(bytes.Slice(LinkKeyPair.KeySize, SealedKeySize).ToArray());
        MixKey(_ephemeral.Agree(RemoteStatic));
        return Open(bytes[(LinkKeyPair.KeySize + SealedKeySize)..].ToArray());
    }

    /// <summary>Writes message 3: the static key and the payload.</summary>
    public byte[] WriteThird(byte[] payload)
    {
        var key = Seal(_static.PublicKey);
        MixKey(_static.Agree(_remoteEphemeral));
        return [.. key, .. Seal(payload)];
    }

    /// <summary>Derives the keys of the finished handshake: the first encrypts what this side sends.</summary>
    public LinkKeys Split() => LinkHash.DeriveKeys(_chainingKey, []);

    public void Dispose()
    {
        _cipher?.Dispose();
        _static.Dispose();
        _ephemeral.Dispose();
        CryptographicOperations.ZeroMemory(_chainingKey);
    }

    private byte[] Seal(byte[] plaintext)
    {
        var ciphertext = new byte[plaintext.Length + AesGcmKey.TagSize];
        _ = _cipher!.Encrypt(Hash, new ArraySegment<byte>(plaintext), ciphertext);
        MixHash(ciphertext);
        return ciphertext;
    }

    private byte[] Open(byte[] ciphertext)
    {
        var plaintext = new byte[ciphertext.Length - AesGcmKey.TagSize];
        _ = _cipher!.Decrypt(Hash, new ArraySegment<byte>(ciphertext), plaintext);
        MixHash(ciphertext);
        return plaintext;
    }

    private void MixHash(byte[] data) => Hash = LinkHash.Compute([.. Hash, .. data]);

    private void MixKey(byte[] input)
    {
        var keys = LinkHash.DeriveKeys(_chainingKey, input);
        CryptographicOperations.ZeroMemory(input);
        CryptographicOperations.ZeroMemory(_chainingKey);
        _chainingKey = keys.First;
        _cipher?.Dispose();
        _cipher = new LinkCipher(keys.Second);
        CryptographicOperations.ZeroMemory(keys.Second);
    }
}
