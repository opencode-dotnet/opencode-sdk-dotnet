using NSubstitute;
using OpenCode.Sdk.Tests.Harness.Abstractions;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions.Testing;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Harness;

public sealed class SessionIsolationTests
{
    [Test]
    public async Task Prepare_Should_Remove_The_Run_Root_When_Windows_Policy_Is_Present()
    {
        if (!OperatingSystem.IsWindows())
        {
            BranchReport.Print("Non-Windows host — session isolation does not probe Windows policy");
            return;
        }

        var fileSystem = new MockFileSystem();
        _ = fileSystem.WithDrive(Environment.SystemDirectory[..2], static _ => { });
        var probe = Substitute.For<IRegistryValueProbe>();
        probe.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(0);
        await AssertRolledBackAsync(fileSystem, probe, @"HKLM\SOFTWARE\Policies\opencode\Config");
    }

    [Test]
    public async Task Prepare_Should_Remove_The_Run_Root_When_The_System_Config_Directory_Is_Present()
    {
        var fileSystem = new MockFileSystem();
        string source;
        if (OperatingSystem.IsWindows())
        {
            var windowsDirectory = Environment.SystemDirectory;
            _ = fileSystem.WithDrive(windowsDirectory[..2], static _ => { });
            source = fileSystem.Path.GetPathRoot(windowsDirectory) + @"ProgramData\opencode";
        }
        else
        {
            source = OperatingSystem.IsMacOS() ? "/Library/Application Support/opencode" : "/etc/opencode";
        }

        _ = fileSystem.Directory.CreateDirectory(source);
        var probe = Substitute.For<IRegistryValueProbe>();
        await AssertRolledBackAsync(fileSystem, probe, source);
        _ = probe.DidNotReceiveWithAnyArgs().Probe(default, string.Empty, string.Empty, default);
    }

    private static async Task AssertRolledBackAsync(MockFileSystem fileSystem, IRegistryValueProbe probe, string source)
    {
        // Creating the run root creates this parent too. Its presence with no children shows the
        // attempt reached root creation and removed the new root during rollback.
        var parent = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "session-roots");
        await Assert.That(parent).Satisfies(path => !fileSystem.Directory.Exists(path));
        var location = new TestRunRootLocation(fileSystem, parent);
        var publishedRoot = SessionIsolation.Root;
        var appliedNames = SessionIsolation.AppliedNames.ToArray();
        string? returnedRoot = null;

        void Prepare()
        {
            using var root = SessionIsolation.Prepare(fileSystem, out _, probe, location);
            returnedRoot = root.Path;
        }

        var refusal = await Assert.That(Prepare).Throws<InvalidOperationException>();

        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{source}' is present. Run the suite on a clean, isolated host.");
        await Assert.That(returnedRoot).IsNull();
        await Assert.That(parent).Satisfies(fileSystem.Directory.Exists);
        await Assert.That(fileSystem.Directory.GetDirectories(parent)).IsEmpty();
        await Assert.That(SessionIsolation.Root).IsEqualTo(publishedRoot);
        await Assert.That(SessionIsolation.AppliedNames).IsEquivalentTo(appliedNames, CollectionOrdering.Any);
    }
}
