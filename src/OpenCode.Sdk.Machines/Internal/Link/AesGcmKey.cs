using System.Buffers.Binary;
using System.Security.Cryptography;
#if !NET
using OpenCode.Sdk.Machines.Internal.Cryptography;
#endif

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// One AES-256-GCM key under the Noise nonce layout: four zero bytes, then a 64-bit big-endian counter.
/// Modern targets use the platform's implementation; the older ones have none and use our own.
/// </summary>
internal sealed class AesGcmKey : IDisposable
{
    public const int KeySize = 32;
    public const int TagSize = 16;

    private const int NonceSize = 12;
    private const int CounterOffset = 4;

#if NET
    private readonly AesGcm _aes;
#else
    private readonly AesGcmDownlevel _aes;
#endif

    public AesGcmKey(byte[] key)
    {
#if NET
        _aes = new AesGcm(key, TagSize);
#else
        _aes = new AesGcmDownlevel(key);
#endif
    }

    /// <summary>Writes the ciphertext and its tag to <paramref name="destination"/>, which has exactly that size.</summary>
    public void Encrypt(ulong counter, byte[] associatedData, ArraySegment<byte> plaintext, ArraySegment<byte> destination)
    {
#if NET
        var sealedBytes = destination.AsSpan();
        _aes.Encrypt(Nonce(counter), plaintext, sealedBytes[..plaintext.Count], sealedBytes[plaintext.Count..], associatedData);
#else
        _aes.Encrypt(Nonce(counter), associatedData, plaintext, destination);
#endif
    }

    /// <summary>Writes the plaintext to <paramref name="destination"/>, which has exactly its size.</summary>
    /// <exception cref="CryptographicException">The ciphertext, its tag or the associated data is not what was encrypted.</exception>
    public void Decrypt(ulong counter, byte[] associatedData, ArraySegment<byte> ciphertext, ArraySegment<byte> destination)
    {
#if NET
        var sealedBytes = ciphertext.AsSpan();
        _aes.Decrypt(Nonce(counter), sealedBytes[..^TagSize], sealedBytes[^TagSize..], destination, associatedData);
#else
        _aes.Decrypt(Nonce(counter), associatedData, ciphertext, destination);
#endif
    }

    public void Dispose() => _aes.Dispose();

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(CounterOffset), counter);
        return nonce;
    }
}
