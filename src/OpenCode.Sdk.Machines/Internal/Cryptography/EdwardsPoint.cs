using System.Diagnostics;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// A point of Ed25519's curve, -x^2 + y^2 = 1 + d x^2 y^2, as four field elements with x = X/Z, y = Y/Z and T = XY/Z
/// (RFC 8032, section 5.1.4). It lives in memory that the caller owns and wipes.
/// </summary>
internal readonly ref struct EdwardsPoint(Span<long> limbs)
{
    public const int Size = 32;

    public const int Limbs = 4 * Field25519.Limbs;

    /// <summary>d = -121665 / 121666.</summary>
    private static readonly long[] D = [-10913610, 13857413, -15372611, 6949391, 114729, -8787816, -6275908, -3247719, -18696448, -12055116];

    private static readonly long[] TwiceD = [-21827239, -5839606, -30745221, 13898782, 229458, 15978800, -12551817, -6495438, 29715968, 9444199];

    /// <summary>The base point: y = 4 / 5, and the even one of its two x.</summary>
    private static readonly long[] BaseX = [-14297830, -7645148, 16144683, -16471763, 27570974, -2696100, -26142465, 8378389, 20764389, 8758491];
    private static readonly long[] BaseY = [-26843541, -6710886, 13421773, -13421773, 26843546, 6710886, -13421773, 13421773, -26843546, -6710886];

    /// <summary>2^((p-1)/4), a square root of -1.</summary>
    private static readonly long[] RootOfMinusOne = [-32595792, -7943725, 9377950, 3500415, 12389472, -272473, -25146209, -2005654, 326686, 11406482];

    private static readonly long[] One = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    private readonly Span<long> _limbs = limbs;

    private Span<long> X => Field25519.At(_limbs, 0);

    private Span<long> Y => Field25519.At(_limbs, 1);

    private Span<long> Z => Field25519.At(_limbs, 2);

    private Span<long> T => Field25519.At(_limbs, 3);

    public void SetToBaseTimes(ReadOnlySpan<byte> scalar)
    {
        var point = new EdwardsPoint(stackalloc long[Limbs]);
        BaseX.CopyTo(point.X);
        BaseY.CopyTo(point.Y);
        One.CopyTo(point.Z);
        Field25519.Multiply(point.T, BaseX, BaseY);
        SetToProduct(point, scalar);
        Secret.Wipe(point._limbs);
    }

    /// <summary>
    /// Sets this point to another one times a number of 32 bytes, and uses the other one up. A ladder as in X25519: the
    /// other point stays one point ahead, and every bit does one addition and one doubling.
    /// </summary>
    public void SetToProduct(EdwardsPoint point, ReadOnlySpan<byte> scalar)
    {
        Debug.Assert(scalar.Length is Size, "The number has 32 bytes.");

        _limbs.Clear();
        Y[0] = 1;
        Z[0] = 1;
        for (var i = 255; i >= 0; i--)
        {
            long bit = (scalar[i >> 3] >> (i & 7)) & 1;
            Field25519.SwapIf(bit, _limbs, point._limbs);
            point.Add(this);
            Add(this);
            Field25519.SwapIf(bit, _limbs, point._limbs);
        }
    }

    /// <summary>
    /// Adds a point, with the names of the text. The formula is complete: it is right for every two points of the curve, also
    /// for equal ones and the neutral one, so nothing has to be asked first.
    /// </summary>
    public void Add(EdwardsPoint other)
    {
        Span<long> memory = stackalloc long[9 * Field25519.Limbs];
        Span<long> a = Field25519.At(memory, 0), b = Field25519.At(memory, 1), c = Field25519.At(memory, 2), d = Field25519.At(memory, 3);
        Span<long> e = Field25519.At(memory, 4), f = Field25519.At(memory, 5), g = Field25519.At(memory, 6), h = Field25519.At(memory, 7);
        var sum = Field25519.At(memory, 8);

        Field25519.Subtract(a, Y, X);
        Field25519.Subtract(sum, other.Y, other.X);
        Field25519.Multiply(a, a, sum);
        Field25519.Add(b, Y, X);
        Field25519.Add(sum, other.Y, other.X);
        Field25519.Multiply(b, b, sum);
        Field25519.Multiply(c, T, TwiceD);
        Field25519.Multiply(c, c, other.T);
        Field25519.Multiply(d, Z, other.Z);
        Field25519.Add(d, d, d);

        Field25519.Subtract(e, b, a);
        Field25519.Subtract(f, d, c);
        Field25519.Add(g, d, c);
        Field25519.Add(h, b, a);
        Field25519.Multiply(X, e, f);
        Field25519.Multiply(Y, g, h);
        Field25519.Multiply(T, e, h);
        Field25519.Multiply(Z, f, g);
        Secret.Wipe(memory);
    }

    /// <summary>Writes y, and the lowest bit of x in the place of its highest one (section 5.1.2).</summary>
    public void Encode(Span<byte> bytes)
    {
        Span<long> memory = stackalloc long[2 * Field25519.Limbs];
        Span<long> inverse = Field25519.At(memory, 0), affine = Field25519.At(memory, 1);
        Span<byte> x = stackalloc byte[Size];
        Field25519.Invert(inverse, Z);
        Field25519.Multiply(affine, X, inverse);
        Field25519.Encode(x, affine);
        Field25519.Multiply(affine, Y, inverse);
        Field25519.Encode(bytes, affine);
        bytes[^1] |= (byte)((x[0] & 1) << 7);
        Secret.Wipe(memory);
        Secret.Wipe(x);
    }

    /// <summary>
    /// Reads the negative of a point (section 5.1.3), which is what the check of a signature needs. It takes only the one canonical
    /// encoding. The bytes are public, so this may branch on them.
    /// </summary>
    public bool TryDecodeNegated(ReadOnlySpan<byte> bytes)
    {
        Span<byte> canonical = stackalloc byte[Size];
        Field25519.Decode(Y, bytes);
        Field25519.Encode(canonical, Y);
        canonical[^1] |= (byte)(bytes[^1] & 0x80);
        if (!canonical.SequenceEqual(bytes) || !TryFindX())
        {
            return false;
        }

        One.CopyTo(Z);
        Field25519.Encode(canonical, X);
        var negative = bytes[^1] >> 7;
        if (negative is 1 && IsZero(canonical))
        {
            return false;
        }

        if ((canonical[0] & 1) == negative)
        {
            Negate(X);
        }

        Field25519.Multiply(T, X, Y);
        return true;
    }

    /// <summary>Tells whether eight times this point is the neutral one. Such a key accepts a signature that nobody made.</summary>
    public bool HasSmallOrder()
    {
        var multiple = new EdwardsPoint(stackalloc long[Limbs]);
        _limbs.CopyTo(multiple._limbs);
        for (var i = 0; i < 3; i++)
        {
            multiple.Add(multiple);
        }

        Span<byte> x = stackalloc byte[Size];
        Field25519.Encode(x, multiple.X);
        return IsZero(x);
    }

    /// <summary>Solves the curve's equation for x: the root of u / v with u = y^2 - 1 and v = d y^2 + 1.</summary>
    private bool TryFindX()
    {
        Span<long> memory = stackalloc long[5 * Field25519.Limbs];
        Span<long> u = Field25519.At(memory, 0), v = Field25519.At(memory, 1), v3 = Field25519.At(memory, 2), v7 = Field25519.At(memory, 3);
        var square = Field25519.At(memory, 4);
        Field25519.Square(u, Y);
        Field25519.Multiply(v, u, D);
        Field25519.Subtract(u, u, One);
        Field25519.Add(v, v, One);

        // The candidate is u v^3 (u v^7)^((p-5)/8), which saves the division.
        Field25519.Square(v3, v);
        Field25519.Multiply(v3, v3, v);
        Field25519.Square(v7, v3);
        Field25519.Multiply(v7, v7, v);
        Field25519.Multiply(X, u, v7);
        Field25519.RaiseForRoot(X, X);
        Field25519.Multiply(X, X, v3);
        Field25519.Multiply(X, X, u);

        // v x^2 is u, or -u when the root of -1 is missing, or u / v has no root.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Field25519.Square(square, X);
            Field25519.Multiply(square, square, v);
            if (AreEqual(square, u))
            {
                return true;
            }

            Field25519.Multiply(X, X, RootOfMinusOne);
        }

        return false;
    }

    private static bool AreEqual(ReadOnlySpan<long> left, ReadOnlySpan<long> right)
    {
        Span<byte> first = stackalloc byte[Size];
        Span<byte> second = stackalloc byte[Size];
        Field25519.Encode(first, left);
        Field25519.Encode(second, right);
        return first.SequenceEqual(second);
    }

    private static bool IsZero(ReadOnlySpan<byte> number) => number.IndexOfAnyExcept((byte)0) < 0;

    private static void Negate(Span<long> number)
    {
        for (var i = 0; i < number.Length; i++)
        {
            number[i] = -number[i];
        }
    }
}
