using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Cryptography;

/// <summary>
/// Wipes temporary secrets in a way that the compiler does not leave out, as it may leave out a plain clear. The platform's method
/// promises that. On the targets without one it is a plain clear, so the promise has to be made here.
/// </summary>
internal static class Secret
{
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static void Wipe(Span<byte> secret) => CryptographicOperations.ZeroMemory(secret);

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static void Wipe(Span<long> secret) => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(secret));
}
