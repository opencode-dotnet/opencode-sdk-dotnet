using System.Globalization;
using System.Numerics;
using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Tests.Cryptography;

public sealed class Scalar25519Tests
{
    /// <summary>No signature reaches these edges: the chance is one in 2^125, or the number is larger than any that signing makes.</summary>
    [Test]
    public async Task MultiplyAdd_Should_Be_Right_At_The_Edges()
    {
        var order = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
        BigInteger[] edges = [0, 1, BigInteger.Pow(2, 252) - 1, BigInteger.Pow(2, 252), order - 1, order, order + 1, BigInteger.Pow(2, 256) - 1];
        var cases = edges.SelectMany(left => edges.SelectMany(right => edges.Select(addend => (Left: left, Right: right, Addend: addend)))).ToArray();

        var wrong = cases.Where(item => MultiplyAdd(item.Left, item.Right, item.Addend) != ((item.Left * item.Right) + item.Addend) % order);

        await Assert.That(wrong).IsEmpty();
    }

    private static BigInteger MultiplyAdd(BigInteger left, BigInteger right, BigInteger addend)
    {
        var result = new byte[Scalar25519.Size + 1];
        Scalar25519.MultiplyAdd(result.AsSpan(0, Scalar25519.Size), Bytes(left), Bytes(right), Bytes(addend));
        return new BigInteger(result);
    }

    private static byte[] Bytes(BigInteger number)
    {
        var bytes = number.ToByteArray();
        Array.Resize(ref bytes, Scalar25519.Size);
        return bytes;
    }
}
