using System.Diagnostics;
using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>The signatures of RFC 8032, section 5.1, with the names of its text.</summary>
internal static class Ed25519
{
    public const int KeySize = 32;
    public const int SignatureSize = 64;

    /// <summary>Computes the public key of a seed (section 5.1.5).</summary>
    public static byte[] ComputePublicKey(byte[] seed)
    {
        Debug.Assert(seed.Length is KeySize, "The caller refuses a seed of another length.");

        var hash = Hash(seed);
        var secretScalar = hash.AsSpan(0, KeySize);
        X25519.Clamp(secretScalar);
        var publicKey = new byte[KeySize];
        EncodeBaseTimes(secretScalar, publicKey);
        Secret.Wipe(hash);
        return publicKey;
    }

    /// <summary>Signs a message (section 5.1.6).</summary>
    public static byte[] Sign(byte[] seed, byte[] publicKey, byte[] message)
    {
        Debug.Assert(seed.Length is KeySize && publicKey.Length is KeySize, "The caller refuses a key of another length.");

        var hash = Hash(seed);
        var secretScalar = hash.AsSpan(0, KeySize);
        X25519.Clamp(secretScalar);
        var prefix = hash.AsSpan(KeySize).ToArray();
        var wideNonce = Hash(prefix, message);
        Span<byte> nonce = stackalloc byte[KeySize];
        Scalar25519.Reduce(nonce, wideNonce);

        var signature = new byte[SignatureSize];
        EncodeBaseTimes(nonce, signature.AsSpan(0, KeySize));
        Span<byte> challenge = stackalloc byte[KeySize];
        Scalar25519.Reduce(challenge, Hash(signature.AsSpan(0, KeySize).ToArray(), publicKey, message));
        Scalar25519.MultiplyAdd(signature.AsSpan(KeySize), challenge, secretScalar, nonce);

        Secret.Wipe(hash);
        Secret.Wipe(prefix);
        Secret.Wipe(wideNonce);
        Secret.Wipe(nonce);
        return signature;
    }

    /// <summary>
    /// Checks a signature (section 5.1.7), more strictly than the text asks: both points must be in their one canonical
    /// encoding, and the key must not be one of the eight of small order, which accept signatures that nobody made.
    /// Everything here is public, so this may stop early.
    /// </summary>
    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        if (publicKey.Length is not KeySize || signature.Length is not SignatureSize)
        {
            return false;
        }

        var r = signature.AsSpan(0, KeySize);
        var s = signature.AsSpan(KeySize);
        var negativeKey = new EdwardsPoint(stackalloc long[EdwardsPoint.Limbs]);
        if (!Scalar25519.IsReduced(s) || !negativeKey.TryDecodeNegated(publicKey) || negativeKey.HasSmallOrder())
        {
            return false;
        }

        // The signature is right when R = S B - k A. Comparing the encoding also refuses an R in another encoding.
        Span<byte> challenge = stackalloc byte[KeySize];
        Scalar25519.Reduce(challenge, Hash(r.ToArray(), publicKey, message));
        var expected = new EdwardsPoint(stackalloc long[EdwardsPoint.Limbs]);
        var keyPart = new EdwardsPoint(stackalloc long[EdwardsPoint.Limbs]);
        expected.SetToBaseTimes(s);
        keyPart.SetToProduct(negativeKey, challenge);
        expected.Add(keyPart);
        Span<byte> encoded = stackalloc byte[KeySize];
        expected.Encode(encoded);
        return encoded.SequenceEqual(r);
    }

    private static void EncodeBaseTimes(ReadOnlySpan<byte> scalar, Span<byte> encoded)
    {
        Span<long> memory = stackalloc long[EdwardsPoint.Limbs];
        var point = new EdwardsPoint(memory);
        point.SetToBaseTimes(scalar);
        point.Encode(encoded);
        Secret.Wipe(memory);
    }

    private static byte[] Hash(params byte[][] parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        foreach (var part in parts)
        {
            hash.AppendData(part);
        }

        return hash.GetHashAndReset();
    }
}
