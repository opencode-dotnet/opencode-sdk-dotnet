using System.Globalization;
using System.IO.Abstractions;
using System.Runtime.InteropServices;
using OpenCode.Sdk.Tests.Harness.Abstractions;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// At the pin, the system configuration directory, the macOS managed-preference plists, and the
/// Windows <c>HKLM\SOFTWARE\Policies\opencode</c> key override the isolated configuration.
/// An owned launch refuses any source whose absence cannot be established from metadata.
/// </summary>
internal static class SystemConfigurationSources
{
    private const string WindowsPolicySubKey = @"SOFTWARE\Policies\opencode";
    private const string WindowsPolicyValueName = "Config";
    private const string WindowsPolicyValue = @"HKLM\" + WindowsPolicySubKey + @"\" + WindowsPolicyValueName;
    private const uint RrfRtAny = 0x0000ffff;
    private const uint RrfNoExpand = 0x10000000;
    private const uint RrfSubkeyWow6464Key = 0x00010000;
    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;

    private static readonly IntPtr LocalMachineHive = new(unchecked((int)0x80000002));
    private static readonly WindowsRegistryValueProbe HostRegistryProbe = new();

    /// <summary>The run-root directory an owned Windows server takes as its <c>ProgramData</c>.</summary>
    /// <param name="fileSystem">The filesystem the run root lives on.</param>
    /// <param name="runRoot">The server's run root.</param>
    /// <returns>The directory used for environment hygiene only.</returns>
    public static string ProgramDataFor(IFileSystem fileSystem, string runRoot) =>
        fileSystem.Path.Combine(runRoot, "programdata");

    /// <summary>The filesystem paths of the configuration sources no environment variable moves.</summary>
    /// <param name="platform">The platform whose sources are resolved.</param>
    /// <param name="userName">The effective macOS user, for the per-user managed-preference plist.</param>
    /// <param name="windowsDirectory">The system directory on Windows, unused elsewhere.</param>
    /// <returns>The paths, in upstream's order.</returns>
    /// <exception cref="InvalidOperationException">The Windows drive is indeterminate.</exception>
    public static IReadOnlyList<string> Unmovable(OSPlatform platform, string userName, string windowsDirectory)
    {
        if (platform == OSPlatform.Windows)
        {
            return [WindowsSource(windowsDirectory)];
        }

        if (platform != OSPlatform.OSX)
        {
            return ["/etc/opencode"];
        }

        const string system = "/Library/Application Support/opencode";
        const string preferences = "/Library/Managed Preferences/";
        const string plist = "ai.opencode.managed.plist";
        if (userName is "" or "." or ".."
            || userName.Contains('/', StringComparison.Ordinal)
            || userName.Contains('\0', StringComparison.Ordinal))
        {
            return [system, preferences + plist];
        }

        return [system, preferences + userName + "/" + plist, preferences + plist];
    }

    /// <summary>Refuses an owned launch when the host's managed sources are present or indeterminate.</summary>
    /// <param name="fileSystem">The filesystem to look on.</param>
    /// <param name="probeRegistry">The metadata probe to substitute for the host probe, if any.</param>
    /// <exception cref="InvalidOperationException">A source is present or indeterminate.</exception>
    public static void RefuseUnmovable(IFileSystem fileSystem, IRegistryValueProbe? probeRegistry = null)
    {
        probeRegistry ??= HostRegistryProbe;
        if (OperatingSystem.IsWindows())
        {
            RefuseUnmovable(fileSystem, OSPlatform.Windows, Environment.UserName, Environment.SystemDirectory, probeRegistry);
            return;
        }

        var platform = OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;
        RefuseUnmovable(fileSystem, platform, Environment.UserName, string.Empty, probeRegistry);
    }

    /// <summary>
    /// Checks source metadata without opening the source. A file where upstream expects a
    /// directory is also refused, because the guard conservatively refuses any existing entry.
    /// </summary>
    /// <param name="fileSystem">The filesystem to look on.</param>
    /// <param name="platform">The platform whose sources are checked.</param>
    /// <param name="userName">The effective macOS user, for the per-user managed-preference plist.</param>
    /// <param name="windowsDirectory">The system directory on Windows, unused elsewhere.</param>
    /// <param name="probeRegistry">The Windows registry metadata probe, unused elsewhere.</param>
    /// <exception cref="InvalidOperationException">A source is present or indeterminate.</exception>
    public static void RefuseUnmovable(
        IFileSystem fileSystem, OSPlatform platform, string userName, string windowsDirectory, IRegistryValueProbe probeRegistry)
    {
        foreach (var path in Unmovable(platform, userName, windowsDirectory))
        {
            try
            {
                _ = fileSystem.File.GetAttributes(path);
            }
            catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw Refusal(path, $"indeterminate: {exception.GetType().Name}: {exception.Message}", exception);
            }

            throw Refusal(path, "present");
        }

        if (platform == OSPlatform.Windows)
        {
            // Upstream v2.6.5 reads HKLM only (packages/core/src/config/discovery.ts:69,155-165
            // and packages/core/src/config/host.bun.ts:26-50).
            // The probe uses RegGetValueW, not RegistryKey.OpenSubKey, which collapses other failures
            // into null as well as a missing key.
            // The guard refuses every value type without expanding any value.
            var status = probeRegistry.Probe(
                LocalMachineHive, WindowsPolicySubKey, WindowsPolicyValueName, RrfRtAny | RrfNoExpand | RrfSubkeyWow6464Key);
            if (status == ErrorSuccess)
            {
                throw Refusal(WindowsPolicyValue, "present");
            }

            if (status != ErrorFileNotFound)
            {
                throw Refusal(WindowsPolicyValue, $"indeterminate: RegGetValueW returned status {status.ToString(CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static InvalidOperationException Refusal(string path, string state, Exception? cause = null) =>
        new($"Machine-wide opencode configuration '{path}' is {state}. Run the suite on a clean, isolated host.", cause);

    private static string WindowsSource(string windowsDirectory)
    {
        // A host's path APIs need not recognize a Windows drive.
        if (windowsDirectory is not [(>= 'A' and <= 'Z') or (>= 'a' and <= 'z'), ':', '\\', ..])
        {
            throw new InvalidOperationException($"The Windows system directory '{windowsDirectory}' is indeterminate: "
                + "expected a drive-rooted path. Run the suite on a clean, isolated host.");
        }

        return windowsDirectory[..3] + @"ProgramData\opencode";
    }
}
