using System.Security.Cryptography;
using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>SHA-256 and Noise's two-output HKDF.</summary>
internal static class LinkHash
{
    public const int HashSize = 32;

    public static byte[] Compute(byte[] data)
    {
#if NET
        return SHA256.HashData(data);
#else
        using var algorithm = SHA256.Create();
        return algorithm.ComputeHash(data);
#endif
    }

    /// <summary>Derives two keys: the bytes of the first, then the bytes of the second.</summary>
    public static LinkKeys DeriveKeys(byte[] chainingKey, byte[] input)
    {
        var temporary = Authenticate(chainingKey, input);
        var first = Authenticate(temporary, [1]);
        byte[] block = [.. first, 2];
        var second = Authenticate(temporary, block);
        Secret.Wipe(temporary);
        Secret.Wipe(block);
        return new LinkKeys(first, second);
    }

    private static byte[] Authenticate(byte[] key, byte[] data)
    {
#if NET
        return HMACSHA256.HashData(key, data);
#else
        using var algorithm = new HMACSHA256(key);
        return algorithm.ComputeHash(data);
#endif
    }
}
