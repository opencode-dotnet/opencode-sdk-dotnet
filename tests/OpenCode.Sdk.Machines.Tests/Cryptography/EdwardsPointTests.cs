using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Tests.Cryptography;

public sealed class EdwardsPointTests
{
    /// <summary>
    /// A point has one name: y = 3, and not y = p + 3; and x = 0 has no sign, here for y = 1 and y = -1. No signature shows
    /// this, because nobody can sign for the first point, and the other two are of small order and refused for that.
    /// </summary>
    [Test]
    [Arguments("0300000000000000000000000000000000000000000000000000000000000000", true)]
    [Arguments("F0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF7F", false)]
    [Arguments("0100000000000000000000000000000000000000000000000000000000000080", false)]
    [Arguments("ECFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", false)]
    public async Task TryDecodeNegated_Should_Take_Only_The_Canonical_Encoding(string encoding, bool accepted)
    {
        ArgumentNullException.ThrowIfNull(encoding);

        await Assert.That(Decodes(Convert.FromHexString(encoding))).IsEqualTo(accepted);
    }

    private static bool Decodes(byte[] encoding) => new EdwardsPoint(stackalloc long[EdwardsPoint.Limbs]).TryDecodeNegated(encoding);
}
