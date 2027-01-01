using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>The machine's long-term Ed25519 key, which the server pairs with its name.</summary>
internal sealed class MachineIdentity
{
    public const int KeySize = Ed25519.KeySize;
    public const int SignatureSize = Ed25519.SignatureSize;

    /// <summary>Initializes the identity of a 32-byte seed.</summary>
    public MachineIdentity(byte[] seed)
    {
        // A longer seed would be cut without an error, and two saved seeds could then be one machine.
        if (seed.Length is not KeySize)
        {
            throw new ArgumentException("A machine's private key has 32 bytes.", nameof(seed));
        }

        Seed = seed;
        PublicKey = Ed25519.ComputePublicKey(seed);
    }

    /// <summary>Gets the private half, a secret.</summary>
    public byte[] Seed { get; }

    public byte[] PublicKey { get; }

    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature) =>
        Ed25519.Verify(publicKey, message, signature);

    public byte[] Sign(byte[] message) => Ed25519.Sign(Seed, PublicKey, message);
}
