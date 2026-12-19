using System.Runtime.InteropServices;
using OpenCode.Sdk.Tests.Harness.Abstractions;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>Checks Windows registry value metadata without requesting its data.</summary>
internal sealed class WindowsRegistryValueProbe : IRegistryValueProbe
{
    public int Probe(IntPtr hive, string subKey, string valueName, uint flags) =>
        NativeMethods.RegGetValueW(hive, subKey, valueName, flags, IntPtr.Zero, IntPtr.Zero, out _);

    private static class NativeMethods
    {
        [DllImport("advapi32", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int RegGetValueW(
            IntPtr hive, string subKey, string valueName, uint flags, IntPtr type, IntPtr data, out uint dataSize);
    }
}
