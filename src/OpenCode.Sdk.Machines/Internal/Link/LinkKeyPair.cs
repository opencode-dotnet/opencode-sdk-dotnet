using System.Security.Cryptography;
using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>An X25519 key pair made for one connection.</summary>
internal sealed class LinkKeyPair : IDisposable
{
    public const int KeySize = X25519.KeySize;

    private readonly byte[] _privateKey;

    /// <summary>Derives the pair of a private key, which it owns and wipes.</summary>
    public LinkKeyPair(byte[] privateKey)
    {
        _privateKey = privateKey;
        PublicKey = new byte[KeySize];
        X25519.ComputePublicKey(privateKey, PublicKey);
    }

    public byte[] PublicKey { get; }

    /// <summary>Computes the secret shared with the owner of <paramref name="publicKey"/>.</summary>
    /// <exception cref="CryptographicException">The key is one that gives every peer the same secret.</exception>
    public byte[] Agree(byte[] publicKey)
    {
        var secret = new byte[KeySize];
        X25519.Agree(_privateKey, publicKey, secret);
        return !CryptographicOperations.FixedTimeEquals(secret, new byte[KeySize])
            ? secret
            : throw new CryptographicException("The peer's key gives no shared secret.");
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(_privateKey);
}
