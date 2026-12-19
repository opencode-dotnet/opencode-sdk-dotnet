namespace OpenCode.Sdk.Tests.Harness.Abstractions;

/// <summary>Returns the Win32 status of a registry value metadata check.</summary>
internal interface IRegistryValueProbe
{
    public int Probe(IntPtr hive, string subKey, string valueName, uint flags);
}
