using Org.BouncyCastle.Math.EC.Rfc8032;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>The machine's long-term Ed25519 key, which the server pairs with its name.</summary>
internal sealed class MachineIdentity
{
    public const int KeySize = 32;
    public const int SignatureSize = 64;

    /// <summary>Initializes the identity of a 32-byte seed.</summary>
    public MachineIdentity(byte[] seed)
    {
        // A longer seed would be cut without an error, and two saved seeds could then be one machine.
        if (seed.Length is not KeySize)
        {
            throw new ArgumentException("A machine's private key has 32 bytes.", nameof(seed));
        }

        Seed = seed;
        PublicKey = new byte[KeySize];
        Ed25519.GeneratePublicKey(seed, 0, PublicKey, 0);
    }

    /// <summary>Gets the private half, a secret.</summary>
    public byte[] Seed { get; }

    public byte[] PublicKey { get; }

    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature) =>
        Ed25519.Verify(signature, 0, publicKey, 0, message, 0, message.Length);

    public byte[] Sign(byte[] message)
    {
        var signature = new byte[SignatureSize];
        Ed25519.Sign(Seed, 0, message, 0, message.Length, signature, 0);
        return signature;
    }
}
