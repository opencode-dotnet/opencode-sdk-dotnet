using System.Diagnostics;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>The key agreement of RFC 7748, section 5, with the names of its text.</summary>
internal static class X25519
{
    public const int KeySize = 32;

    private const int Elements = 13;

    /// <summary>(486662 - 2) / 4, from the curve's equation.</summary>
    private static readonly long[] A24 = [121665, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Computes the public key of a private one: the agreement with the curve's base point, 9.</summary>
    public static void ComputePublicKey(ReadOnlySpan<byte> privateKey, Span<byte> publicKey)
    {
        Span<byte> basePoint = stackalloc byte[KeySize];
        basePoint.Clear();
        basePoint[0] = 9;
        Agree(privateKey, basePoint, publicKey);
    }

    /// <summary>
    /// Computes the secret shared with the owner of <paramref name="publicKey"/>. It is all zero for the few keys that give
    /// every peer the same secret, and the caller has to refuse that.
    /// </summary>
    public static void Agree(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> publicKey, Span<byte> secret)
    {
        Debug.Assert(privateKey.Length is KeySize && publicKey.Length is KeySize && secret.Length is KeySize, "X25519 works on 32 bytes.");

        Span<byte> scalar = stackalloc byte[KeySize];
        privateKey.CopyTo(scalar);
        Clamp(scalar);

        Span<long> memory = stackalloc long[Elements * Field25519.Limbs];
        memory.Clear();
        Span<long> x2 = Field25519.At(memory, 0), z2 = Field25519.At(memory, 1);
        Climb(memory, scalar, publicKey);

        Field25519.Invert(z2, z2);
        Field25519.Multiply(x2, x2, z2);
        Field25519.Encode(secret, x2);
        Secret.Wipe(memory);
        Secret.Wipe(scalar);
    }

    /// <summary>
    /// Makes a multiple of the cofactor 8, so that a point of small order gives zero, with the highest bit at one place, so
    /// that the ladder has the same length for every key (section 5, <c>decodeScalar25519</c>).
    /// </summary>
    public static void Clamp(Span<byte> scalar)
    {
        scalar[0] &= 0b1111_1000;
        scalar[^1] &= 0b0111_1111;
        scalar[^1] |= 0b0100_0000;
    }

    /// <summary>
    /// The Montgomery ladder. After each bit, (x2 : z2) is the point times the bits so far, and (x3 : z3) is one point more.
    /// Every bit does the same work; it only decides, by a swap without a branch, which of the two is doubled.
    /// </summary>
    private static void Climb(Span<long> memory, ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> publicKey)
    {
        Span<long> x2 = Field25519.At(memory, 0), z2 = Field25519.At(memory, 1), x3 = Field25519.At(memory, 2), z3 = Field25519.At(memory, 3);
        Span<long> x1 = Field25519.At(memory, 4), a = Field25519.At(memory, 5), aa = Field25519.At(memory, 6), b = Field25519.At(memory, 7);
        Span<long> bb = Field25519.At(memory, 8), e = Field25519.At(memory, 9), da = Field25519.At(memory, 10), cb = Field25519.At(memory, 11);
        var sum = Field25519.At(memory, 12);

        Field25519.Decode(x1, publicKey);
        x1.CopyTo(x3);
        x2[0] = 1;
        z3[0] = 1;
        long swapped = 0;
        for (var t = 254; t >= 0; t--)
        {
            long bit = (scalar[t >> 3] >> (t & 7)) & 1;
            Field25519.SwapIf(swapped ^ bit, x2, x3);
            Field25519.SwapIf(swapped ^ bit, z2, z3);
            swapped = bit;

            Field25519.Add(a, x2, z2);
            Field25519.Square(aa, a);
            Field25519.Subtract(b, x2, z2);
            Field25519.Square(bb, b);
            Field25519.Subtract(e, aa, bb);

            // C = x3 + z3 and D = x3 - z3 of the text.
            Field25519.Add(sum, x3, z3);
            Field25519.Multiply(cb, sum, b);
            Field25519.Subtract(sum, x3, z3);
            Field25519.Multiply(da, sum, a);

            Field25519.Add(sum, da, cb);
            Field25519.Square(x3, sum);
            Field25519.Subtract(sum, da, cb);
            Field25519.Square(z3, sum);
            Field25519.Multiply(z3, x1, z3);

            Field25519.Multiply(x2, aa, bb);
            Field25519.Multiply(sum, A24, e);
            Field25519.Add(sum, aa, sum);
            Field25519.Multiply(z2, e, sum);
        }

        Field25519.SwapIf(swapped, x2, x3);
        Field25519.SwapIf(swapped, z2, z3);
    }
}
