#if !NET
using System.Security.Cryptography;
using System.Text.Json;
using OpenCode.Sdk.Machines.Internal.Cryptography;
using OpenCode.Sdk.Machines.Tests.Cryptography.Support;

namespace OpenCode.Sdk.Machines.Tests.Cryptography;

/// <summary>Only the asset for .NET Framework and <c>netstandard2.0</c> has this code; the others use the platform's.</summary>
public sealed class AesGcmDownlevelTests
{
    [Test]
    public async Task Encrypt_And_Decrypt_Should_Judge_As_Wycheproof()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.aes_gcm_test.json");
        var cases = fixture.RootElement.GetProperty("testGroups").EnumerateArray()
            .Where(static group => group.GetProperty("keySize").GetInt32() is 256 && group.GetProperty("ivSize").GetInt32() is 96)
            .SelectMany(static group => group.GetProperty("tests").EnumerateArray()).ToArray();

        var wrong = cases.Where(static item =>
        {
            byte[] sealedBytes = [.. item.Bytes("ct"), .. item.Bytes("tag")];
            var text = Open(item, "iv", "aad", sealedBytes);
            return item.Text("result") is "valid"
                ? text?.SequenceEqual(item.Bytes("msg")) is not true || !Seal(item, "iv", "aad", "msg").SequenceEqual(sealedBytes)
                : text is not null;
        }).Select(static item => $"{item.GetProperty("tcId")} {item.Text("comment")}");

        await Assert.That(cases.Length).IsEqualTo(66);
        await Assert.That(wrong).IsEmpty();
    }

    /// <summary>Two of the texts are longer than the key stream that is made at once.</summary>
    [Test]
    public async Task Encrypt_And_Decrypt_Should_Agree_With_Another_Implementation()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.random-cases.json");
        var cases = fixture.RootElement.GetProperty("aesGcm").EnumerateArray().ToArray();

        var wrong = cases.Where(static item =>
            !Seal(item, "nonce", "associatedData", "plaintext").SequenceEqual(item.Bytes("sealed"))
            || Open(item, "nonce", "associatedData", item.Bytes("sealed"))?.SequenceEqual(item.Bytes("plaintext")) is not true)
            .Select(static item => item.Text("key"));

        await Assert.That(cases.Count(static item => item.Text("plaintext").Length > 2 * 4_096)).IsGreaterThan(0);
        await Assert.That(wrong).IsEmpty();
    }

    private static byte[] Seal(JsonElement item, string nonce, string associatedData, string plaintext)
    {
        using var cipher = new AesGcmDownlevel(item.Bytes("key"));
        var text = item.Bytes(plaintext);
        var sealedBytes = new byte[text.Length + AesGcmDownlevel.TagSize];
        cipher.Encrypt(item.Bytes(nonce), item.Bytes(associatedData), text, sealedBytes);
        return sealedBytes;
    }

    /// <summary>Gives null for a refusal, which must leave the destination as it was.</summary>
    private static byte[]? Open(JsonElement item, string nonce, string associatedData, byte[] sealedBytes)
    {
        const byte untouched = 0xa5;
        using var cipher = new AesGcmDownlevel(item.Bytes("key"));
        var text = Enumerable.Repeat(untouched, sealedBytes.Length - AesGcmDownlevel.TagSize).ToArray();
        try
        {
            cipher.Decrypt(item.Bytes(nonce), item.Bytes(associatedData), sealedBytes, text);
            return text;
        }
        catch (CryptographicException) when (text.All(static value => value is untouched))
        {
            return null;
        }
    }
}
#endif
