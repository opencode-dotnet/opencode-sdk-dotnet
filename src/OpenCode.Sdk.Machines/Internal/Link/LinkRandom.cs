using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>Random bytes for keys, from the operating system.</summary>
internal static class LinkRandom
{
    public static byte[] GetBytes(int count)
    {
#if NET
        return RandomNumberGenerator.GetBytes(count);
#else
        var bytes = new byte[count];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(bytes);
        return bytes;
#endif
    }
}
