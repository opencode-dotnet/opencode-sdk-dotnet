using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Tests.Link;

public sealed class LinkCipherTests
{
    /// <summary>
    /// The expected bytes come from Node's AES-GCM and the Noise text, not from this code: two sides with the same
    /// wrong new key would understand each other. The third message is the first one under the new key.
    /// </summary>
    [Test]
    public async Task Encrypt_Should_Change_The_Key_After_Every_Interval()
    {
        var key = Enumerable.Repeat((byte)0x11, AesGcmKey.KeySize).ToArray();
        using var cipher = new LinkCipher(key, rekeyInterval: 2);
        var messages = new List<string>();
        foreach (var value in (byte[])[0x41, 0x42, 0x43])
        {
            var frame = new byte[1 + AesGcmKey.TagSize];
            _ = cipher.Encrypt([], new ArraySegment<byte>([value]), frame);
            messages.Add(Convert.ToHexString(frame));
        }

        await Assert.That(string.Join(' ', messages)).IsEqualTo(
            "85D8B17E30E7A861AFFF826A66F9E619EC 8B128DCFD2F24F5878F32AFF5EB2785D9D 76E3DF98AC840A26F7523D7D2BFD65FB6A");
    }
}
