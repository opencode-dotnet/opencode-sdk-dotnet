using System.Buffers.Binary;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// Arithmetic modulo p = 2^255 - 19, the field of X25519 and Ed25519. A number is ten limbs of 26 and 25 bits in turn, the
/// smallest first; limb i counts 2^ceil(25.5 i). This is the representation of the public "ref10" code.
/// </summary>
/// <remarks>
/// <para>Every method takes secrets. None has a branch or an index that depends on a limb: the loops run over public
/// positions only.</para>
/// <para>Limbs are signed. A result of <see cref="Multiply"/> or <see cref="Decode"/> is "small": its limbs stay below 2^25 and
/// 2^24 in size, but for a few units. <see cref="Multiply"/> takes a sum of up to three small numbers. Its largest intermediate value is
/// below 19 * (5 * (3 * 2^25)^2 + 5 * 2 * (3 * 2^24)^2), about 2^60.3, and fits into 63 bits.</para>
/// </remarks>
internal static class Field25519
{
    public const int Limbs = 10;
    public const int Size = 32;

    /// <summary>Gets the field element at a position of a memory that holds several.</summary>
    public static Span<long> At(Span<long> memory, int index) => memory.Slice(index * Limbs, Limbs);

    public static void Add(Span<long> result, ReadOnlySpan<long> left, ReadOnlySpan<long> right)
    {
        for (var i = 0; i < Limbs; i++)
        {
            result[i] = left[i] + right[i];
        }
    }

    public static void Subtract(Span<long> result, ReadOnlySpan<long> left, ReadOnlySpan<long> right)
    {
        for (var i = 0; i < Limbs; i++)
        {
            result[i] = left[i] - right[i];
        }
    }

    /// <summary>Multiplies as on paper, two limbs of the left number at a time. The result may be one of the factors.</summary>
    public static void Multiply(Span<long> result, ReadOnlySpan<long> left, ReadOnlySpan<long> right)
    {
        Span<long> product = stackalloc long[2 * Limbs];
        product.Clear();
        for (var i = 0; i < Limbs; i += 2)
        {
            // 32-bit factors, on purpose. In a 32-bit process .NET multiplies two 64-bit numbers in a helper that
            // branches on their upper halves, and these are secret.
            int even = (int)left[i], odd = (int)left[i + 1];
            for (var j = 0; j < Limbs; j += 2)
            {
                int low = (int)right[j], high = (int)right[j + 1];
                product[i + j] += (long)even * low;
                product[i + j + 1] += ((long)even * high) + ((long)odd * low);

                // Both positions were rounded up by half a bit, so together they are one bit too high.
                product[i + j + 2] += (long)(2 * odd) * high;
            }
        }

        // Limb i + 10 counts 2^255 times limb i, and 2^255 = 19 modulo p.
        for (var i = 0; i < Limbs; i++)
        {
            result[i] = product[i] + Times19(product[i + Limbs]);
        }

        Secret.Wipe(product);

        // The first pass leaves a large first limb, because the top runs into it. The second pass spreads that.
        Carry(result);
        Carry(result);
    }

    public static void Square(Span<long> result, ReadOnlySpan<long> value) => Multiply(result, value, value);

    /// <summary>Computes value^(p-2), which is the inverse (Fermat). Zero stays zero.</summary>
    /// <remarks>p - 2 = 2^255 - 21 has only ones in binary, except at the bits 2 and 4.</remarks>
    public static void Invert(Span<long> result, ReadOnlySpan<long> value) => Power(result, value, topBit: 254, firstZero: 2, secondZero: 4);

    /// <summary>Computes value^((p-5)/8), the step before a square root (RFC 8032, section 5.1.3).</summary>
    /// <remarks>(p - 5) / 8 = 2^252 - 3 has only ones in binary, except at bit 1.</remarks>
    public static void RaiseForRoot(Span<long> result, ReadOnlySpan<long> value) => Power(result, value, topBit: 251, firstZero: 1, secondZero: 1);

    /// <summary>Swaps the two when <paramref name="bit"/> is 1, and does the same work when it is 0.</summary>
    public static void SwapIf(long bit, Span<long> left, Span<long> right)
    {
        // 0 gives no bits, 1 gives all of them.
        var mask = -bit;
        for (var i = 0; i < left.Length; i++)
        {
            var difference = mask & (left[i] ^ right[i]);
            left[i] ^= difference;
            right[i] ^= difference;
        }
    }

    /// <summary>Reads 32 bytes, the smallest first. The top bit is not a part of the number (RFC 7748, section 5).</summary>
    public static void Decode(Span<long> result, ReadOnlySpan<byte> bytes)
    {
        // Eight more bytes, so that the last limbs can be read as whole 64-bit numbers too.
        Span<byte> padded = stackalloc byte[Size + sizeof(ulong)];
        padded.Clear();
        bytes[..Size].CopyTo(padded);
        for (var i = 0; i < Limbs; i++)
        {
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(padded[(Position(i) >> 3)..]) >> (Position(i) & 7);
            result[i] = (long)bits & ((1L << Width(i)) - 1);
        }

        Secret.Wipe(padded);
        Carry(result);
    }

    /// <summary>Writes the one representation below p of a small number, which may be a few units off or negated.</summary>
    public static void Encode(Span<byte> bytes, ReadOnlySpan<long> value)
    {
        Span<long> number = stackalloc long[Limbs];
        value[..Limbs].CopyTo(number);

        // How often p fits into the number: -1, 0 or 1. Start with 19 times the number's share of 2^255, rounded, and let it
        // run through all limbs; what comes out at the top is the answer (the proof is in ref10's fe_tobytes). Starting with
        // a plain 19 looks simpler, but is wrong for the numbers from -19 to -1.
        var times = (Times19(number[Limbs - 1]) + (1L << 24)) >> 25;
        for (var i = 0; i < Limbs; i++)
        {
            times = (number[i] + times) >> Width(i);
        }

        // Subtracting p that often is adding 19 that often, and dropping what runs over 2^255 below.
        number[0] += Times19(times);
        Span<byte> padded = stackalloc byte[Size + sizeof(ulong)];
        padded.Clear();
        long carry = 0;
        for (var i = 0; i < Limbs; i++)
        {
            var limb = number[i] + carry;
            carry = limb >> Width(i);
            var bits = (ulong)(limb - (carry << Width(i))) << (Position(i) & 7);
            var target = padded[(Position(i) >> 3)..];
            BinaryPrimitives.WriteUInt64LittleEndian(target, BinaryPrimitives.ReadUInt64LittleEndian(target) | bits);
        }

        padded[..Size].CopyTo(bytes);
        Secret.Wipe(padded);
        Secret.Wipe(number);
    }

    /// <summary>Squares and multiplies. The exponent is a public constant, so the branch on its bits tells nothing.</summary>
    private static void Power(Span<long> result, ReadOnlySpan<long> value, int topBit, int firstZero, int secondZero)
    {
        Span<long> power = stackalloc long[Limbs];
        value[..Limbs].CopyTo(power);
        for (var bit = topBit - 1; bit >= 0; bit--)
        {
            Square(power, power);
            if (bit != firstZero && bit != secondZero)
            {
                Multiply(power, power, value);
            }
        }

        power.CopyTo(result);
        Secret.Wipe(power);
    }

    /// <summary>Moves what is above a limb's width into the next limb, and from the last one back into the first.</summary>
    private static void Carry(Span<long> value)
    {
        long carry = 0;
        for (var i = 0; i < Limbs; i++)
        {
            // Rounds to the nearest instead of down, so a limb can be negative and is at most half its width in size.
            var limb = value[i] + carry;
            carry = (limb + (1L << (Width(i) - 1))) >> Width(i);
            value[i] = limb - (carry << Width(i));
        }

        value[0] += Times19(carry);
    }

    /// <summary>Shifts instead of a 64-bit multiplication, for the reason in <see cref="Multiply"/>.</summary>
    private static long Times19(long value) => (value << 4) + (value << 1) + value;

    /// <summary>The width of a limb in bits: 26, 25, 26, …</summary>
    private static int Width(int limb) => 26 - (limb & 1);

    /// <summary>The first bit of a limb: 0, 26, 51, 77, … = ceil(25.5 * limb).</summary>
    private static int Position(int limb) => ((51 * limb) + 1) >> 1;
}
