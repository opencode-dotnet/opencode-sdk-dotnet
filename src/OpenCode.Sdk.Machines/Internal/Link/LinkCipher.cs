using System.Diagnostics;
using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// One direction of the link, a Noise CipherState: a key and the counter of its next message. After every
/// <c>rekeyInterval</c> messages it replaces its key, and the other side counts the same messages, so nothing
/// on the wire says when. One caller at a time uses it; only <see cref="End"/> may come from another thread.
/// </summary>
internal sealed class LinkCipher : IDisposable
{
    /// <summary>Upstream's interval: at most 64 GiB under one key.</summary>
    public const int DefaultRekeyInterval = 1 << 20;

    /// <summary>The last counter, which Noise keeps for making the next key. No message may use it.</summary>
    private const ulong RekeyCounter = ulong.MaxValue;

    private readonly int _rekeyInterval;
    private AesGcmKey _key;
    private ulong _counter;
    private volatile bool _ended;

    /// <summary>Initializes the direction. The key is copied, and the caller wipes its own. Only a test gives another interval or counter.</summary>
    public LinkCipher(byte[] key, int rekeyInterval = DefaultRekeyInterval, ulong counter = 0)
    {
        _key = new AesGcmKey(key);
        _counter = counter;
        _rekeyInterval = rekeyInterval;
    }

    /// <summary>Encrypts the next message into <paramref name="destination"/> and returns the bytes written.</summary>
    public int Encrypt(byte[] associatedData, ArraySegment<byte> plaintext, byte[] destination)
    {
        ThrowIfEnded();
        var length = plaintext.Count + AesGcmKey.TagSize;
        _key.Encrypt(_counter, associatedData, plaintext, new ArraySegment<byte>(destination, 0, length));
        Advance();
        return length;
    }

    /// <summary>Decrypts the next message into <paramref name="destination"/> and returns the bytes written.</summary>
    public int Decrypt(byte[] associatedData, ArraySegment<byte> ciphertext, byte[] destination)
    {
        ThrowIfEnded();
        Debug.Assert(ciphertext.Count >= AesGcmKey.TagSize, "The caller checks the length of what it received.");
        var length = ciphertext.Count - AesGcmKey.TagSize;
        _key.Decrypt(_counter, associatedData, ciphertext, new ArraySegment<byte>(destination, 0, length));
        Advance();
        return length;
    }

    /// <summary>Refuses every later message.</summary>
    public void End() => _ended = true;

    public void Dispose()
    {
        End();
        _key.Dispose();
    }

    private void ThrowIfEnded()
    {
        if (_ended || _counter is RekeyCounter)
        {
            throw new OpenCodeTransportException("The opencode machine link has ended.");
        }
    }

    private void Advance()
    {
        _counter++;
        if (_counter % (ulong)_rekeyInterval is 0)
        {
            Rekey();
        }
    }

    /// <summary>Noise's default REKEY: the first 32 bytes of 32 zero bytes encrypted under the last counter.</summary>
    private void Rekey()
    {
        var output = new byte[AesGcmKey.KeySize + AesGcmKey.TagSize];
        _key.Encrypt(RekeyCounter, [], new ArraySegment<byte>(new byte[AesGcmKey.KeySize]), new ArraySegment<byte>(output));
        _key.Dispose();
        var key = output.AsSpan(0, AesGcmKey.KeySize).ToArray();
        _key = new AesGcmKey(key);
        CryptographicOperations.ZeroMemory(key);
        CryptographicOperations.ZeroMemory(output);
    }
}
