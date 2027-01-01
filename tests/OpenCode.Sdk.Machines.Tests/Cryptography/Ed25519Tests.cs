using OpenCode.Sdk.Machines.Internal.Cryptography;
using OpenCode.Sdk.Machines.Tests.Cryptography.Support;

namespace OpenCode.Sdk.Machines.Tests.Cryptography;

public sealed class Ed25519Tests
{
    /// <summary>
    /// Wycheproof leaves 29 signatures to us. We refuse the eight whose key has a small order, because such a key accepts a
    /// signature that nobody made. We accept the other 21: their key has a part of small order, and nobody can forge for it.
    /// </summary>
    [Test]
    public async Task Verify_Should_Judge_Wycheproofs_Signatures()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.ed25519_test.json");
        var wrong = new List<string>();
        var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("testGroups").EnumerateArray())
        {
            var publicKey = group.GetProperty("publicKey").Bytes("pk");
            foreach (var item in group.GetProperty("tests").EnumerateArray())
            {
                count++;
                var expected = item.Text("result") is "valid"
                    || (item.Text("result") is "acceptable" && item.GetProperty("flags")[0].GetString() is "MixedOrderPublicKey");
                if (Ed25519.Verify(publicKey, item.Bytes("msg"), item.Bytes("sig")) != expected)
                {
                    wrong.Add($"{item.GetProperty("tcId")} {item.Text("comment")}");
                }
            }
        }

        await Assert.That(count).IsEqualTo(210);
        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    [Arguments("Cryptography.rfc8032.json")]
    [Arguments("Cryptography.random-cases.json")]
    public async Task Sign_Should_Give_The_Signature_That_Others_Give(string name)
    {
        using var fixture = await CryptographyFixture.LoadAsync(name);

        var cases = fixture.RootElement.GetProperty("ed25519").EnumerateArray().ToArray();
        var wrong = cases.Where(static item =>
        {
            var publicKey = Ed25519.ComputePublicKey(item.Bytes("seed"));
            var signature = Ed25519.Sign(item.Bytes("seed"), publicKey, item.Bytes("message"));
            return !publicKey.SequenceEqual(item.Bytes("publicKey")) || !signature.SequenceEqual(item.Bytes("signature"))
                || !Ed25519.Verify(publicKey, item.Bytes("message"), signature);
        }).Select(static item => item.Text("seed"));

        await Assert.That(cases).IsNotEmpty();
        await Assert.That(wrong).IsEmpty();
    }
}
