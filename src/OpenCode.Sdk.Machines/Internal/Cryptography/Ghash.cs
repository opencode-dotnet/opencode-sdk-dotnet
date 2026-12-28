#if !NET
using System.Buffers.Binary;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// GHASH, the checksum inside AES-GCM (NIST SP 800-38D, section 6.4). The usual fast way looks secret bytes up in a table,
/// and the cache tells which. This is the way without a table of BearSSL's <c>ghash_ctmul.c</c>.
/// </summary>
internal sealed class Ghash(ReadOnlySpan<byte> key)
{
    public const int BlockSize = 16;

    private ulong _keyHigh = BinaryPrimitives.ReadUInt64BigEndian(key);
    private ulong _keyLow = BinaryPrimitives.ReadUInt64BigEndian(key[sizeof(ulong)..]);
    private ulong _high;
    private ulong _low;

    /// <summary>Adds data, filled up with zeros to whole blocks.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        for (; data.Length >= BlockSize; data = data[BlockSize..])
        {
            AppendBlock(BinaryPrimitives.ReadUInt64BigEndian(data), BinaryPrimitives.ReadUInt64BigEndian(data[sizeof(ulong)..]));
        }

        if (!data.IsEmpty)
        {
            Span<byte> last = stackalloc byte[BlockSize];
            last.Clear();
            data.CopyTo(last);
            AppendBlock(BinaryPrimitives.ReadUInt64BigEndian(last), BinaryPrimitives.ReadUInt64BigEndian(last[sizeof(ulong)..]));
        }
    }

    /// <summary>Adds the two lengths in bits, writes the checksum, and starts again from nothing.</summary>
    public void Finish(int associatedLength, int ciphertextLength, Span<byte> checksum)
    {
        AppendBlock((ulong)associatedLength * 8, (ulong)ciphertextLength * 8);
        BinaryPrimitives.WriteUInt64BigEndian(checksum, _high);
        BinaryPrimitives.WriteUInt64BigEndian(checksum[sizeof(ulong)..], _low);
        _high = 0;
        _low = 0;
    }

    public void Wipe()
    {
        Volatile.Write(ref _keyHigh, 0);
        Volatile.Write(ref _keyLow, 0);
        Volatile.Write(ref _high, 0);
        Volatile.Write(ref _low, 0);
    }

    /// <summary>Adds a block and multiplies by the key, modulo x^128 + x^7 + x^2 + x + 1. GCM writes the bits of a number in reverse.</summary>
    private void AppendBlock(ulong high, ulong low)
    {
        high ^= _high;
        low ^= _low;

        // Karatsuba: three products of 64 bits instead of four.
        Multiply(low, _keyLow, out var lowest, out var lowMiddle);
        Multiply(high, _keyHigh, out var highMiddle, out var highest);
        Multiply(low ^ high, _keyLow ^ _keyHigh, out var crossLow, out var crossHigh);
        crossLow ^= lowest ^ highMiddle;
        crossHigh ^= lowMiddle ^ highest;
        lowMiddle ^= crossLow;
        highMiddle ^= crossHigh;

        // The product of two reversed numbers is one bit too far to the right.
        highest = (highest << 1) | (highMiddle >> 63);
        highMiddle = (highMiddle << 1) | (lowMiddle >> 63);
        lowMiddle = (lowMiddle << 1) | (lowest >> 63);
        lowest <<= 1;

        // The lower half counts x^128 and more, so it goes back in as 1 + x + x^2 + x^7.
        highMiddle ^= lowest ^ (lowest >> 1) ^ (lowest >> 2) ^ (lowest >> 7);
        lowMiddle ^= (lowest << 63) ^ (lowest << 62) ^ (lowest << 57);
        highest ^= lowMiddle ^ (lowMiddle >> 1) ^ (lowMiddle >> 2) ^ (lowMiddle >> 7);
        highMiddle ^= (lowMiddle << 63) ^ (lowMiddle << 62) ^ (lowMiddle << 57);
        _high = highest;
        _low = highMiddle;
    }

    private static void Multiply(ulong left, ulong right, out ulong low, out ulong high)
    {
        uint leftLow = (uint)left, leftHigh = (uint)(left >> 32), rightLow = (uint)right, rightHigh = (uint)(right >> 32);
        low = MultiplyWithoutCarry(leftLow, rightLow);
        high = MultiplyWithoutCarry(leftHigh, rightHigh);
        var middle = MultiplyWithoutCarry(leftLow ^ leftHigh, rightLow ^ rightHigh) ^ low ^ high;
        low ^= middle << 32;
        high ^= middle >> 32;
    }

    /// <summary>
    /// Multiplies as if 1 + 1 were 0. Each factor is split into four with three empty bits between two used ones. A sum of at
    /// most eight ones fits into these gaps, so no carry reaches the next used bit, and the masks drop the rest. The factors
    /// have 32 bits for the reason in <see cref="Field25519.Multiply"/>.
    /// </summary>
    private static ulong MultiplyWithoutCarry(uint left, uint right)
    {
        const uint first = 0x1111_1111, second = 0x2222_2222, third = 0x4444_4444, fourth = 0x8888_8888;
        uint a = left & first, b = left & second, c = left & third, d = left & fourth;
        uint e = right & first, f = right & second, g = right & third, h = right & fourth;
        return ((((ulong)a * e) ^ ((ulong)b * h) ^ ((ulong)c * g) ^ ((ulong)d * f)) & 0x1111_1111_1111_1111)
            | ((((ulong)a * f) ^ ((ulong)b * e) ^ ((ulong)c * h) ^ ((ulong)d * g)) & 0x2222_2222_2222_2222)
            | ((((ulong)a * g) ^ ((ulong)b * f) ^ ((ulong)c * e) ^ ((ulong)d * h)) & 0x4444_4444_4444_4444)
            | ((((ulong)a * h) ^ ((ulong)b * g) ^ ((ulong)c * f) ^ ((ulong)d * e)) & 0x8888_8888_8888_8888);
    }
}
#endif
