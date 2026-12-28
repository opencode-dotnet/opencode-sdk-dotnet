using System.Security.Cryptography;
using System.Text.Json;
using OpenCode.Sdk.Machines.Internal.Cryptography;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Tests.Cryptography.Support;

namespace OpenCode.Sdk.Machines.Tests.Cryptography;

public sealed class X25519Tests
{
    /// <summary>31 of these keys give every peer the secret zero. The link has to refuse them.</summary>
    [Test]
    public async Task Agree_Should_Give_Wycheproofs_Secrets_And_Refuse_Zero()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.x25519_test.json");
        var cases = fixture.RootElement.GetProperty("testGroups").EnumerateArray()
            .SelectMany(static group => group.GetProperty("tests").EnumerateArray()).ToArray();

        var wrong = cases.Where(static item => !IsRight(Agree(item, "private", "public"), item.Bytes("shared")))
            .Select(static item => $"{item.GetProperty("tcId")} {item.Text("comment")}");

        await Assert.That(cases.Length).IsEqualTo(518);
        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    public async Task Agree_Should_Give_The_Secrets_Of_Another_Implementation()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.random-cases.json");

        var cases = fixture.RootElement.GetProperty("x25519").EnumerateArray().ToArray();
        var wrong = cases.Where(static item => !IsRight(Agree(item, "privateKey", "publicKey"), item.Bytes("secret")))
            .Select(static item => item.Text("privateKey"));

        await Assert.That(cases).IsNotEmpty();
        await Assert.That(wrong).IsEmpty();
    }

    /// <summary>RFC 7748, section 5.2: each secret is the next private key, so an error in a rare case does not stay hidden.</summary>
    [Test]
    public async Task Agree_Should_Survive_A_Thousand_Rounds()
    {
        var key = new byte[X25519.KeySize];
        key[0] = 9;
        var point = key;
        for (var round = 0; round < 1_000; round++)
        {
            var next = new byte[X25519.KeySize];
            X25519.Agree(key, point, next);
            point = key;
            key = next;
        }

        await Assert.That(Convert.ToHexString(key)).IsEqualTo("684CF59BA83309552800EF566F2F4D3C1C3887C49360E3875F2EB94D99532C51");
    }

    private static bool IsRight(byte[]? secret, byte[] expected) =>
        expected.All(static value => value is 0) ? secret is null : secret?.SequenceEqual(expected) is true;

    /// <summary>Gives null when the link refuses the key.</summary>
    private static byte[]? Agree(JsonElement item, string privateKey, string publicKey)
    {
        using var pair = new LinkKeyPair(item.Bytes(privateKey));
        try
        {
            return pair.Agree(item.Bytes(publicKey));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
