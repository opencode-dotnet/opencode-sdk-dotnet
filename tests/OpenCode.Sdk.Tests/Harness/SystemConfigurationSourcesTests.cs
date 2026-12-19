using System.IO.Abstractions;
using System.Runtime.InteropServices;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using OpenCode.Sdk.Tests.Harness.Abstractions;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions.Testing;
using Testably.Abstractions.Testing.Initializer;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// The machine-wide sources no variable moves, per platform, and the metadata probe that refuses a
/// present or indeterminate one.
/// </summary>
public sealed class SystemConfigurationSourcesTests
{
    private const string WindowsDirectory = @"E:\WINDOWS";
    private const string WindowsConfig = @"E:\ProgramData\opencode";
    private const string WindowsPolicyValue = @"HKLM\SOFTWARE\Policies\opencode\Config";
    private const string LinuxConfig = "/etc/opencode";

    [Test]
    [Arguments(@"E:\WINDOWS\system32", WindowsConfig)]
    [Arguments(@"c:\windows", @"c:\ProgramData\opencode")]
    public async Task Unmovable_Should_Use_The_Windows_Drive(string windowsDirectory, string expected)
    {
        var paths = SystemConfigurationSources.Unmovable(OSPlatform.Windows, "dev", windowsDirectory);

        await Assert.That(paths).IsEquivalentTo([expected], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(@"\\host\share\Windows")]
    [Arguments(@"\\?\C:\Windows")]
    [Arguments("Windows")]
    [Arguments("C:Windows")]
    [Arguments("C:/Windows")]
    [Arguments("")]
    public async Task Unmovable_Should_Refuse_An_Indeterminate_Windows_Drive(string windowsDirectory)
    {
        var refusal = await Assert.That(() => SystemConfigurationSources.Unmovable(OSPlatform.Windows, "dev", windowsDirectory))
            .Throws<InvalidOperationException>();

        await Assert.That(refusal?.Message).IsEqualTo(
            $"The Windows system directory '{windowsDirectory}' is indeterminate: expected a drive-rooted path. "
            + "Run the suite on a clean, isolated host.");
    }

    [Test]
    [Arguments("")]
    [Arguments(".")]
    [Arguments("..")]
    [Arguments("../../tmp/evil")]
    [Arguments("a/b")]
    [Arguments("a\0b")]
    public async Task Unmovable_Should_Omit_Only_The_Per_User_Plist_When_The_Name_Is_Invalid(string userName)
    {
        ArgumentNullException.ThrowIfNull(userName);

        var paths = SystemConfigurationSources.Unmovable(OSPlatform.OSX, userName, string.Empty);

        await Assert.That(paths).IsEquivalentTo(
            ["/Library/Application Support/opencode", "/Library/Managed Preferences/ai.opencode.managed.plist"],
            CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(WindowsConfig, true, true)]
    [Arguments(WindowsConfig, false, true)]
    [Arguments(@"C:\ProgramData\opencode", true, false)]
    [Arguments(null, false, false)]
    public async Task RefuseUnmovable_Should_Probe_Only_The_Windows_Drive(string? source, bool asDirectory, bool shouldRefuse)
    {
#if NET
        BranchReport.Print("Simulated Windows filesystem");
        var fileSystem = new MockFileSystem(options => options
            .SimulatingOperatingSystem(SimulationMode.Windows)
            .UseCurrentDirectory(@"C:\"));
#else
        if (!OperatingSystem.IsWindows())
        {
            BranchReport.Print("Non-Windows host — this target cannot simulate a Windows filesystem");
            return;
        }

        BranchReport.Print("Host Windows filesystem semantics");
        var fileSystem = new MockFileSystem();
        _ = fileSystem.WithDrive("C:", static _ => { });
#endif
        _ = fileSystem.WithDrive("E:", static _ => { });
        if (source is not null)
        {
            if (asDirectory)
            {
                _ = fileSystem.Directory.CreateDirectory(source);
            }
            else
            {
                _ = fileSystem.Initialize().With(new FileDescription(source, string.Empty));
            }
        }

        var probe = Substitute.For<IRegistryValueProbe>();
        probe.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(2);
        void Refuse() => SystemConfigurationSources.RefuseUnmovable(fileSystem, OSPlatform.Windows, "dev", WindowsDirectory, probe);

        if (!shouldRefuse)
        {
            await Assert.That(Refuse).ThrowsNothing();
            return;
        }

        var refusal = await Assert.That(Refuse).Throws<InvalidOperationException>();
        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{WindowsConfig}' is present. Run the suite on a clean, isolated host.");
        _ = probe.DidNotReceiveWithAnyArgs().Probe(default, string.Empty, string.Empty, default);
    }

    [Test]
    [Arguments(nameof(FileNotFoundException), true)]
    [Arguments(nameof(DirectoryNotFoundException), true)]
    [Arguments(nameof(UnauthorizedAccessException), false)]
    [Arguments(nameof(IOException), false)]
    public async Task RefuseUnmovable_Should_Classify_Metadata_Errors(string typeName, bool missing)
    {
        const string detail = "test metadata probe failure";
        Exception failure = typeName switch
        {
            nameof(FileNotFoundException) => new FileNotFoundException(detail),
            nameof(DirectoryNotFoundException) => new DirectoryNotFoundException(detail),
            nameof(UnauthorizedAccessException) => new UnauthorizedAccessException(detail),
            _ => new IOException(detail),
        };
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.File.GetAttributes(LinuxConfig).Throws(failure);
        var probe = Substitute.For<IRegistryValueProbe>();

        void Refuse() => SystemConfigurationSources.RefuseUnmovable(fileSystem, OSPlatform.Linux, "dev", string.Empty, probe);

        if (missing)
        {
            await Assert.That(Refuse).ThrowsNothing();
            _ = probe.DidNotReceiveWithAnyArgs().Probe(default, string.Empty, string.Empty, default);
            return;
        }

        var refusal = await Assert.That(Refuse).Throws<InvalidOperationException>();
        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{LinuxConfig}' is indeterminate: {typeName}: {detail}. "
            + "Run the suite on a clean, isolated host.");
        _ = probe.DidNotReceiveWithAnyArgs().Probe(default, string.Empty, string.Empty, default);
    }

    [Test]
    public async Task RefuseUnmovable_Should_Accept_A_Missing_Windows_Policy_Value()
    {
        var fileSystem = WithoutWindowsSystemConfig();
        var probe = Substitute.For<IRegistryValueProbe>();
        probe.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(2);

        await Assert.That(() => SystemConfigurationSources.RefuseUnmovable(fileSystem, OSPlatform.Windows, "dev", WindowsDirectory, probe))
            .ThrowsNothing();
        _ = probe.Received(1).Probe(new IntPtr(unchecked((int)0x80000002)), @"SOFTWARE\Policies\opencode", "Config", 0x1001ffffu);
        _ = probe.ReceivedWithAnyArgs(1).Probe(default, string.Empty, string.Empty, default);
    }

    [Test]
    [Arguments(0, "present")]
    [Arguments(3, "indeterminate: RegGetValueW returned status 3")]
    [Arguments(5, "indeterminate: RegGetValueW returned status 5")]
    [Arguments(87, "indeterminate: RegGetValueW returned status 87")]
    public async Task RefuseUnmovable_Should_Refuse_A_Present_Or_Indeterminate_Windows_Policy(int status, string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var fileSystem = WithoutWindowsSystemConfig();
        var probe = Substitute.For<IRegistryValueProbe>();
        probe.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(status);

        void Refuse() => SystemConfigurationSources.RefuseUnmovable(fileSystem, OSPlatform.Windows, "dev", WindowsDirectory, probe);

        var refusal = await Assert.That(Refuse).Throws<InvalidOperationException>();

        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{WindowsPolicyValue}' is {state}. Run the suite on a clean, isolated host.");
    }

    [Test]
    public async Task RefuseUnmovable_Should_Omit_The_Registry_Probe_On_Non_Windows()
    {
        var fileSystem = new MockFileSystem();
        var probe = Substitute.For<IRegistryValueProbe>();

        await Assert.That(() => SystemConfigurationSources.RefuseUnmovable(
            fileSystem, OSPlatform.Linux, "dev", string.Empty, probe)).ThrowsNothing();
        await Assert.That(() => SystemConfigurationSources.RefuseUnmovable(
            fileSystem, OSPlatform.OSX, "dev", string.Empty, probe)).ThrowsNothing();
        _ = probe.DidNotReceiveWithAnyArgs().Probe(default, string.Empty, string.Empty, default);
    }

    private static IFileSystem WithoutWindowsSystemConfig()
    {
        var fileSystem = Substitute.For<IFileSystem>();
        fileSystem.File.GetAttributes(WindowsConfig).Throws(new DirectoryNotFoundException());
        return fileSystem;
    }
}
