using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>Wipes temporary secrets in a way that the compiler does not leave out, as it may leave out a plain clear.</summary>
internal static class Secret
{
    public static void Wipe(Span<byte> secret) => CryptographicOperations.ZeroMemory(secret);

    public static void Wipe(Span<long> secret) => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(secret));
}
