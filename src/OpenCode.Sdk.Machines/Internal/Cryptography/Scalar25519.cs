namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// Arithmetic modulo L = 2^252 + c, the number of points that the base point of Ed25519 reaches. The reduction is TweetNaCl's
/// (public domain): one byte in each limb, and no division.
/// </summary>
internal static class Scalar25519
{
    public const int Size = 32;

    private const int WideSize = 64;

    /// <summary>L, the smallest byte first. The upper half is 2^252, the lower half is c.</summary>
    private static ReadOnlySpan<byte> Order =>
    [
        0xed, 0xd3, 0xf5, 0x5c, 0x1a, 0x63, 0x12, 0x58, 0xd6, 0x9c, 0xf7, 0xa2, 0xde, 0xf9, 0xde, 0x14,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x10,
    ];

    /// <summary>Tells whether a number is below L. The numbers are public, so this may stop at the first difference.</summary>
    public static bool IsReduced(ReadOnlySpan<byte> number)
    {
        for (var i = Size - 1; i >= 0; i--)
        {
            if (number[i] != Order[i])
            {
                return number[i] < Order[i];
            }
        }

        return false;
    }

    /// <summary>Reduces a SHA-512 hash.</summary>
    public static void Reduce(Span<byte> result, ReadOnlySpan<byte> wide)
    {
        Span<long> limbs = stackalloc long[WideSize];
        for (var i = 0; i < WideSize; i++)
        {
            limbs[i] = wide[i];
        }

        Reduce(result, limbs);
        Secret.Wipe(limbs);
    }

    public static void MultiplyAdd(Span<byte> result, ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, ReadOnlySpan<byte> addend)
    {
        Span<long> limbs = stackalloc long[WideSize];
        limbs.Clear();
        for (var i = 0; i < Size; i++)
        {
            limbs[i] += addend[i];
            for (var j = 0; j < Size; j++)
            {
                limbs[i + j] += left[i] * right[j];
            }
        }

        Reduce(result, limbs);
        Secret.Wipe(limbs);
    }

    /// <summary>Takes limbs below 2^21, which is what <see cref="MultiplyAdd"/> makes at most: 32 * 255^2 + 255.</summary>
    private static void Reduce(Span<byte> result, Span<long> limbs)
    {
        // Limb i counts 2^256 times limb i - 32, and 2^256 = 16 * 2^252 = -16 c modulo L. So the upper limbs go, from the
        // top, by subtracting 16 c of each. c has 16 bytes. Four more places take the carry. The first step finds large limbs
        // there and hands on up to 3,316, from the second one on it is at most 1. So every limb stays below 2^21, and 32-bit
        // factors are enough (see Field25519.Multiply). Both are signed, because .NET multiplies a signed and an unsigned one
        // in that helper too.
        for (var i = WideSize - 1; i >= Size; i--)
        {
            var factor = 16 * (int)limbs[i];
            var target = limbs.Slice(i - Size, 21);
            long carry = 0;
            for (var j = 0; j < 20; j++)
            {
                var part = (int)Order[j];
                var limb = target[j] + carry - ((long)factor * part);
                carry = (limb + 128) >> 8;
                target[j] = limb - (carry << 8);
            }

            target[20] += carry;
            limbs[i] = 0;
        }

        // Every limb is now between -129 and 129. What the last one has above its lowest four bits counts 2^252, so it goes
        // the same way. The rest is between -2^252 and L. If it is negative, the last limb is, and L is added once.
        SubtractOrder(limbs, (int)(limbs[Size - 1] >> 4));
        SubtractOrder(limbs, (int)(limbs[Size - 1] >> 8));
        for (var i = 0; i < Size; i++)
        {
            result[i] = (byte)limbs[i];
        }
    }

    /// <summary>Subtracts L that often. The last limb keeps the sign of the whole number.</summary>
    private static void SubtractOrder(Span<long> limbs, int times)
    {
        long carry = 0;
        for (var i = 0; i < Size; i++)
        {
            var part = (int)Order[i];
            var limb = limbs[i] + carry - ((long)times * part);
            carry = i < Size - 1 ? limb >> 8 : 0;
            limbs[i] = limb - (carry << 8);
        }
    }
}
