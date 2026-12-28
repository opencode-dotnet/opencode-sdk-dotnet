#if !NET
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// AES-256-GCM with a nonce of 12 and a tag of 16 bytes (NIST SP 800-38D) for the targets whose .NET has none. The platform's
/// AES makes the key stream; the counter mode and the checksum around it are here. One caller at a time uses it.
/// </summary>
internal sealed class AesGcmDownlevel : IDisposable
{
    public const int NonceSize = 12;
    public const int TagSize = 16;

    private const int BlockSize = Ghash.BlockSize;
    private const int BufferSize = 256 * BlockSize;

    private readonly Aes _aes = Aes.Create();
    private readonly ICryptoTransform _blockCipher;
    private readonly Ghash _checksum;
    private readonly byte[] _counters = new byte[BufferSize];
    private readonly byte[] _keyStream = new byte[BufferSize];

    /// <summary>Initializes the cipher. The key is copied, and the caller wipes its own.</summary>
    public AesGcmDownlevel(byte[] key)
    {
        // One block at a time, without a chain: the counter mode makes every input block itself, and no two are the same.
        _aes.Mode = CipherMode.ECB;
        _aes.Padding = PaddingMode.None;
        _aes.Key = key;
        _blockCipher = _aes.CreateEncryptor();

        // The checksum's key is the encrypted zero block.
        MakeKeyStream(BlockSize);
        _checksum = new Ghash(_keyStream);
        Secret.Wipe(_keyStream);
    }

    /// <summary>Writes the ciphertext and its tag to <paramref name="destination"/>, which has exactly that size.</summary>
    public void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> associatedData, ReadOnlySpan<byte> plaintext, Span<byte> destination)
    {
        var ciphertext = destination[..^TagSize];
        ApplyKeyStream(nonce, plaintext, ciphertext);
        ComputeTag(nonce, associatedData, ciphertext, destination[^TagSize..]);
    }

    /// <summary>Checks the tag, and only then writes the plaintext to <paramref name="destination"/>, which has exactly its size.</summary>
    /// <exception cref="CryptographicException">The ciphertext, its tag or the associated data is not what was encrypted.</exception>
    public void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> associatedData, ReadOnlySpan<byte> sealedBytes, Span<byte> destination)
    {
        var ciphertext = sealedBytes[..^TagSize];
        Span<byte> tag = stackalloc byte[TagSize];
        ComputeTag(nonce, associatedData, ciphertext, tag);
        var isGenuine = CryptographicOperations.FixedTimeEquals(tag, sealedBytes[^TagSize..]);

        // For a forged text this is the tag that would have been right.
        Secret.Wipe(tag);
        if (!isGenuine)
        {
            throw new CryptographicException("The ciphertext could not be authenticated.");
        }

        ApplyKeyStream(nonce, ciphertext, destination);
    }

    public void Dispose()
    {
        _blockCipher.Dispose();
        _aes.Dispose();
        _checksum.Wipe();
        Secret.Wipe(_keyStream);
    }

    /// <summary>Encrypts or decrypts, which is the same. Counter 1 belongs to the tag, so the text starts at 2.</summary>
    private void ApplyKeyStream(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var counter = 2U;
        while (!input.IsEmpty)
        {
            var length = Math.Min(input.Length, BufferSize);
            var blocks = (length + BlockSize - 1) / BlockSize;
            for (var i = 0; i < blocks; i++)
            {
                WriteCounter(nonce, counter++, _counters.AsSpan(i * BlockSize));
            }

            MakeKeyStream(blocks * BlockSize);
            Combine(input[..length], _keyStream, output);
            input = input[length..];
            output = output[length..];
        }

        Secret.Wipe(_keyStream);
    }

    private void ComputeTag(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> associatedData, ReadOnlySpan<byte> ciphertext, Span<byte> tag)
    {
        _checksum.Append(associatedData);
        _checksum.Append(ciphertext);
        Span<byte> checksum = stackalloc byte[TagSize];
        _checksum.Finish(associatedData.Length, ciphertext.Length, checksum);
        WriteCounter(nonce, 1, _counters);
        MakeKeyStream(BlockSize);
        Combine(checksum, _keyStream, tag);
        Secret.Wipe(checksum);
        Secret.Wipe(_keyStream.AsSpan(0, BlockSize));
    }

    private void MakeKeyStream(int length) => _ = _blockCipher.TransformBlock(_counters, 0, length, _keyStream, 0);

    private static void WriteCounter(ReadOnlySpan<byte> nonce, uint counter, Span<byte> block)
    {
        Debug.Assert(nonce.Length is NonceSize, "Another length would leave a part of the last nonce, or lose a part of this one.");

        nonce.CopyTo(block);
        BinaryPrimitives.WriteUInt32BigEndian(block[NonceSize..], counter);
    }

    private static void Combine(ReadOnlySpan<byte> input, ReadOnlySpan<byte> keyStream, Span<byte> output)
    {
        var i = 0;
        for (; i <= input.Length - sizeof(ulong); i += sizeof(ulong))
        {
            var combined = BinaryPrimitives.ReadUInt64LittleEndian(input[i..]) ^ BinaryPrimitives.ReadUInt64LittleEndian(keyStream[i..]);
            BinaryPrimitives.WriteUInt64LittleEndian(output[i..], combined);
        }

        for (; i < input.Length; i++)
        {
            output[i] = (byte)(input[i] ^ keyStream[i]);
        }
    }
}
#endif
