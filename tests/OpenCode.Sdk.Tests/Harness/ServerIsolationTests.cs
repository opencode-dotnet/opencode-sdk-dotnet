using System.Runtime.InteropServices;
using NSubstitute;
using OpenCode.Sdk.Tests.Harness.Abstractions;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions.Testing;
using Testably.Abstractions.Testing.Initializer;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Harness;

public sealed class ServerIsolationTests
{
    private readonly IRegistryValueProbe _missingRegistryValue = Substitute.For<IRegistryValueProbe>();

    public ServerIsolationTests()
    {
        _missingRegistryValue.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(2);
    }

    [Test]
    public async Task For_Should_Name_An_Existing_Home_Beneath_The_Run_Root()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        _ = fileSystem.Directory.CreateDirectory(runRoot);

        var environment = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;

        // The two places an owned server takes its home from: upstream's own override
        // (packages/util/src/global.ts:17 at the pin) and the variable os.homedir() reads on this
        // platform. MockFileSystem simulates the host OS, so the platform branch matches it.
        _ = environment.TryGetValue("OPENCODE_TEST_HOME", out var home);
        await Assert.That(home).Satisfies(fileSystem.Directory.Exists);
        await Assert.That(home is { } path
            && path.StartsWith(runRoot + fileSystem.Path.DirectorySeparatorChar, StringComparison.Ordinal)).IsTrue();
        _ = environment.TryGetValue(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME", out var platformHome);
        await Assert.That(platformHome).IsEqualTo(home);
        await Assert.That(environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"]).IsEqualTo("false");
        await Assert.That(environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"]).IsEqualTo("false");
    }

    /// <summary>
    /// Windows keeps per-user stores, gcloud's application default credentials among them, under
    /// two variables of their own; elsewhere they live under the home the map already moves.
    /// </summary>
    [Test]
    public async Task For_Should_Move_The_Windows_Per_User_Stores_Into_The_Home()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        var environment = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;

        var home = environment["HOME"];
        _ = environment.TryGetValue("APPDATA", out var roaming);
        _ = environment.TryGetValue("LOCALAPPDATA", out var local);
        var windows = OperatingSystem.IsWindows();
        await Assert.That(roaming).IsEqualTo(windows ? fileSystem.Path.Combine(home, "AppData", "Roaming") : null);
        await Assert.That(local).IsEqualTo(windows ? fileSystem.Path.Combine(home, "AppData", "Local") : null);
        await Assert.That([roaming, local]).All().Satisfy(store => store.Satisfies(path => path is null || fileSystem.Directory.Exists(path)));
    }

    [Test]
    public async Task For_Should_Leave_An_Interactive_Shell_Nothing_To_Ask()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        _ = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment.TryGetValue("HOME", out var home);

        // A terminal the server opens runs the user's own shell in this home. zsh answers a home
        // without startup files with its first-run wizard, which waits for a key and swallows the
        // line a test submits.
        await Assert.That(home).IsNotNull();
        await Assert.That(fileSystem.Path.Combine(home, ".zshrc")).Satisfies(fileSystem.File.Exists);
    }

    [Test]
    public async Task For_Should_Share_One_Transpiler_Cache_Outside_Every_Run_Root()
    {
        var fileSystem = new MockFileSystem();
        var runs = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "runs");
        var first = fileSystem.Path.Combine(runs, "first");
        var second = fileSystem.Path.Combine(runs, "second");

        var firstEnvironment = ServerIsolation.For(fileSystem, first, _missingRegistryValue).Environment;
        var secondEnvironment = ServerIsolation.For(fileSystem, second, _missingRegistryValue).Environment;
        _ = firstEnvironment.TryGetValue("BUN_RUNTIME_TRANSPILER_CACHE_PATH", out var firstCache);
        _ = secondEnvironment.TryGetValue("BUN_RUNTIME_TRANSPILER_CACHE_PATH", out var secondCache);

        // Bun keeps this cache under XDG_CACHE_HOME unless told otherwise, so an isolated cache root
        // makes every server start transpile the pinned source from cold.
        await Assert.That(firstCache).IsNotNull();
        await Assert.That(secondCache).IsEqualTo(firstCache);
        await Assert.That(firstCache is { } cache
            && !cache.StartsWith(first + fileSystem.Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !cache.StartsWith(second + fileSystem.Path.DirectorySeparatorChar, StringComparison.Ordinal)).IsTrue();
    }

    /// <summary>
    /// Project configuration discovery walks from a location to the drive root, so every owned
    /// server is launched with upstream's own switch for it on.
    /// </summary>
    [Test]
    public async Task For_Should_Turn_Project_Configuration_Discovery_Off()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        var environment = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;

        await Assert.That(environment["OPENCODE_DISABLE_PROJECT_CONFIG"]).IsEqualTo("1");
    }

    /// <summary>
    /// The server whose subject is project configuration takes the same map with discovery on,
    /// set rather than left out, because every child of the session inherits it off.
    /// </summary>
    [Test]
    public async Task ForProjectConfiguration_Should_Differ_Only_In_Turning_Discovery_On()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        var isolated = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;
        var discovering = ServerIsolation.ForProjectConfiguration(fileSystem, runRoot, _missingRegistryValue).Environment;

        await Assert.That(discovering["OPENCODE_DISABLE_PROJECT_CONFIG"]).IsEqualTo("0");
        // Dictionary/set membership is the contract; enumeration order is not.
        await Assert.That(discovering.Keys).IsEquivalentTo(isolated.Keys, CollectionOrdering.Any);
        await Assert.That(discovering.Where(pair => pair.Key != "OPENCODE_DISABLE_PROJECT_CONFIG" && isolated[pair.Key] != pair.Value)).IsEmpty();
    }

    /// <summary>
    /// The server's temp root is the runtime's temp directory plus its own name, so the variables
    /// the runtime reads it from on this platform name an existing directory inside the run root.
    /// </summary>
    [Test]
    public async Task For_Should_Name_An_Existing_Temp_Directory_Beneath_The_Run_Root()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        var environment = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;

        var temporary = environment["TMPDIR"];
        await Assert.That(temporary).Satisfies(fileSystem.Directory.Exists);
        await Assert.That(temporary.StartsWith(runRoot + fileSystem.Path.DirectorySeparatorChar, StringComparison.Ordinal)).IsTrue();
        _ = environment.TryGetValue("TMP", out var tmp);
        _ = environment.TryGetValue("TEMP", out var temp);
        var windows = OperatingSystem.IsWindows();
        await Assert.That(tmp).IsEqualTo(windows ? temporary : null);
        await Assert.That(temp).IsEqualTo(windows ? temporary : null);
    }

    [Test]
    public async Task ConfirmHonored_Should_Refuse_A_Server_That_Opened_No_Database_Under_The_Run_Root()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        var isolation = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue);

        var exception = await Assert.That(() => isolation.ConfirmHonored("The server under test")).Throws<InvalidOperationException>();

        await Assert.That(exception!.Message).Contains("The server under test");
        await Assert.That(exception.Message).Contains(isolation.Environment["XDG_DATA_HOME"]);
    }

    [Test]
    public async Task ConfirmHonored_Should_Accept_The_Database_Where_OPENCODE_DB_Points()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        var isolation = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue);
        _ = fileSystem.Initialize().With(new FileDescription(isolation.Environment["OPENCODE_DB"], string.Empty));

        await Assert.That(() => isolation.ConfirmHonored("The server under test")).ThrowsNothing();
    }

    /// <summary>
    /// A server that no longer reads OPENCODE_DB but still takes XDG_DATA_HOME keeps its database
    /// inside the run root, so it is isolated, and the check says so.
    /// </summary>
    [Test]
    public async Task ConfirmHonored_Should_Accept_A_Database_Anywhere_Under_The_Isolated_Data_Root()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        var isolation = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue);
        var database = fileSystem.Path.Combine(isolation.Environment["XDG_DATA_HOME"], "opencode", "opencode.db");
        _ = fileSystem.Initialize().With(new FileDescription(database, string.Empty));

        await Assert.That(() => isolation.ConfirmHonored("The server under test")).ThrowsNothing();
    }

    /// <summary>
    /// On Windows the map gives each child an empty ProgramData of its own for environment
    /// hygiene only. The system configuration directory resolves independently.
    /// </summary>
    [Test]
    public async Task For_Should_Give_A_Windows_Server_An_Empty_ProgramData_Of_Its_Own()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");

        var environment = ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue).Environment;

        _ = environment.TryGetValue("ProgramData", out var programData);
        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(programData).IsNull();
            return;
        }

        var expected = fileSystem.Path.Combine(runRoot, "programdata");
        await Assert.That(programData).IsEqualTo(expected);
        await Assert.That(expected).Satisfies(fileSystem.Directory.Exists);
        await Assert.That(fileSystem.Directory.EnumerateFileSystemEntries(expected)).IsEmpty();
    }

    /// <summary>
    /// The sources no variable moves, in upstream's order at the pin
    /// (packages/core/src/config/discovery.ts:28-40): the system directory on Linux; on macOS the
    /// system directory and the per-user, then the machine, managed-preference plist.
    /// </summary>
    [Test]
    public async Task Unmovable_Should_Name_Upstreams_System_Sources_On_Linux_And_MacOS()
    {
        await Assert.That(SystemConfigurationSources.Unmovable(OSPlatform.Linux, "dev", string.Empty))
            .IsEquivalentTo(["/etc/opencode"], CollectionOrdering.Matching);
        await Assert.That(SystemConfigurationSources.Unmovable(OSPlatform.OSX, "dev", string.Empty)).IsEquivalentTo(
            [
                "/Library/Application Support/opencode",
                "/Library/Managed Preferences/dev/ai.opencode.managed.plist",
                "/Library/Managed Preferences/ai.opencode.managed.plist",
            ], CollectionOrdering.Matching);
    }

    /// <summary>
    /// The guard conservatively refuses either kind of entry at any of the macOS sources.
    /// That includes a file at the system directory path even though upstream only loads a directory there.
    /// </summary>
    [Test]
    [Arguments("/Library/Application Support/opencode", true)]
    [Arguments("/Library/Application Support/opencode", false)]
    [Arguments("/Library/Managed Preferences/dev/ai.opencode.managed.plist", false)]
    [Arguments("/Library/Managed Preferences/ai.opencode.managed.plist", false)]
    public async Task RefuseUnmovable_Should_Refuse_A_MacOS_Source_That_Is_A_Directory_Or_A_File(string present, bool asDirectory)
    {
        await Assert.That(() => SystemConfigurationSources.RefuseUnmovable(
            new MockFileSystem(), OSPlatform.OSX, "dev", string.Empty, _missingRegistryValue)).ThrowsNothing();
        var fileSystem = new MockFileSystem();
        if (asDirectory)
        {
            _ = fileSystem.Directory.CreateDirectory(present);
        }
        else
        {
            _ = fileSystem.Initialize().With(new FileDescription(present, "{}"));
        }

        var refusal = await Assert.That(() => SystemConfigurationSources.RefuseUnmovable(
            fileSystem, OSPlatform.OSX, "dev", string.Empty, _missingRegistryValue)).Throws<InvalidOperationException>();
        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{present}' is present. Run the suite on a clean, isolated host.");
    }

    /// <summary>
    /// On every OS a clean host is accepted and an owned launch refuses to start when its
    /// machine-wide configuration source is present. Windows takes the drive from the real system directory.
    /// </summary>
    [Test]
    public async Task For_Should_Refuse_A_Machine_Wide_Configuration_No_Variable_Moves()
    {
        var fileSystem = new MockFileSystem();
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        await Assert.That(() => ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue)).ThrowsNothing();

        string present;
        if (OperatingSystem.IsWindows())
        {
            var windowsDirectory = Environment.SystemDirectory;
            await Assert.That(windowsDirectory).Matches(@"^[A-Za-z]:\\");
            present = fileSystem.Path.GetPathRoot(windowsDirectory) + @"ProgramData\opencode";
        }
        else
        {
            present = OperatingSystem.IsMacOS() ? "/Library/Application Support/opencode" : "/etc/opencode";
        }

        _ = fileSystem.Directory.CreateDirectory(present);
        var refusal = await Assert.That(() => ServerIsolation.For(fileSystem, runRoot, _missingRegistryValue)).Throws<InvalidOperationException>();
        await Assert.That(refusal?.Message).IsEqualTo(
            $"Machine-wide opencode configuration '{present}' is present. Run the suite on a clean, isolated host.");
    }

    [Test]
    public async Task For_Should_Forward_The_Windows_Policy_Probe_In_Both_Launch_Modes()
    {
        if (!OperatingSystem.IsWindows())
        {
            BranchReport.Print("Non-Windows host — neither launch mode probes Windows policy");
            return;
        }

        var fileSystem = new MockFileSystem();
        _ = fileSystem.WithDrive(Environment.SystemDirectory[..2], static _ => { });
        var runRoot = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "run");
        var probe = Substitute.For<IRegistryValueProbe>();
        probe.Probe(default, string.Empty, string.Empty, default).ReturnsForAnyArgs(0);
        const string expected = @"Machine-wide opencode configuration 'HKLM\SOFTWARE\Policies\opencode\Config' is present. "
            + "Run the suite on a clean, isolated host.";

        var standard = await Assert.That(() => ServerIsolation.For(fileSystem, runRoot, probe)).Throws<InvalidOperationException>();
        await Assert.That(standard?.Message).IsEqualTo(expected);
        _ = probe.ReceivedWithAnyArgs(1).Probe(default, string.Empty, string.Empty, default);

        var project = await Assert.That(() => ServerIsolation.ForProjectConfiguration(fileSystem, runRoot, probe)).Throws<InvalidOperationException>();
        await Assert.That(project?.Message).IsEqualTo(expected);
        _ = probe.ReceivedWithAnyArgs(2).Probe(default, string.Empty, string.Empty, default);
    }
}
