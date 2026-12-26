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
            var valid = item.Text("result") is "valid";
            return Encrypts(item, "iv", "aad", "msg", sealedBytes) != valid || Decrypts(item, "iv", "aad", "msg", sealedBytes) != valid;
        }).Select(static item => $"{item.GetProperty("tcId")} {item.Text("comment")}");

        await Assert.That(cases.Length).IsEqualTo(66);
        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    public async Task Encrypt_And_Decrypt_Should_Agree_With_Another_Implementation()
    {
        using var fixture = await CryptographyFixture.LoadAsync("Cryptography.random-cases.json");

        var wrong = fixture.RootElement.GetProperty("aesGcm").EnumerateArray().Where(static item =>
            !Encrypts(item, "nonce", "associatedData", "plaintext", item.Bytes("sealed"))
            || !Decrypts(item, "nonce", "associatedData", "plaintext", item.Bytes("sealed"))).Select(static item => item.Text("key"));

        await Assert.That(wrong).IsEmpty();
    }

    private static bool Encrypts(JsonElement item, string nonce, string associatedData, string plaintext, byte[] expected)
    {
        using var cipher = new AesGcmDownlevel(item.Bytes("key"));
        var actual = new byte[expected.Length];
        cipher.Encrypt(item.Bytes(nonce), item.Bytes(associatedData), item.Bytes(plaintext), actual);
        return actual.SequenceEqual(expected);
    }

    /// <summary>A refused text must leave the destination as it was.</summary>
    private static bool Decrypts(JsonElement item, string nonce, string associatedData, string plaintext, byte[] sealedBytes)
    {
        using var cipher = new AesGcmDownlevel(item.Bytes("key"));
        var actual = new byte[sealedBytes.Length - AesGcmDownlevel.TagSize];
        try
        {
            cipher.Decrypt(item.Bytes(nonce), item.Bytes(associatedData), sealedBytes, actual);
            return actual.SequenceEqual(item.Bytes(plaintext));
        }
        catch (CryptographicException) when (actual.All(static value => value is 0))
        {
            return false;
        }
    }
}
#endif
