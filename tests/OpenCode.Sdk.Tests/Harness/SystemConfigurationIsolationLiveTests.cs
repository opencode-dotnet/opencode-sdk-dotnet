using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// The Windows Bun host uses the machine's system drive for managed configuration at the pin.
/// The run-root <c>ProgramData</c> remains environment hygiene; the harness checks the real
/// machine path before launching.
/// </summary>
[NotInParallel(ParallelConstraintKeys.ServerProcess)]
public sealed class SystemConfigurationIsolationLiveTests
{
    private readonly RealFileSystem _fileSystem = new();

    /// <summary>
    /// The same launch reports the isolated global document and leaves out the document in the
    /// run-root <c>ProgramData</c>. The global document shows that the listing can report seeded files.
    /// </summary>
    [Test]
    [Timeout(240_000)]
    public async Task GetConfigAsync_Should_List_The_Global_Document_Without_Reading_Relocated_ProgramData(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            BranchReport.Print("POSIX — ProgramData is a Windows environment variable");
            return;
        }

        using var runRoot = new TestRunRoot(_fileSystem);
        var global = await SeedDocumentAsync(_fileSystem.Path.Combine(runRoot.Path, "config", "opencode"), cancellationToken);
        var relocated = await SeedDocumentAsync(
            _fileSystem.Path.Combine(SystemConfigurationSources.ProgramDataFor(_fileSystem, runRoot.Path), "opencode"), cancellationToken);
        await using var server = await new PinnedServerLaunch(_fileSystem).StartAsync(runRoot, cancellationToken: cancellationToken);
        using var workspace = new TestWorkspace(_fileSystem, runRoot.Path);
        using var client = server.CreateClient(options => options.Location = new LocationSelector { Directory = workspace.Path });

        var response = await client.Config.GetConfigAsync(cancellationToken: cancellationToken);

        await Assert.That(response.Status).IsEqualTo(200);
        var documents = response.Config.OfType<ConfigDocument>().Select(static document => document.Path).OfType<string>().ToList();
        Console.WriteLine("system-config-isolation: documents " + string.Join(", ", documents));
        await Assert.That(documents).Contains(path => string.Equals(path, global, StringComparison.OrdinalIgnoreCase));
        await Assert.That(documents).DoesNotContain(path => string.Equals(path, relocated, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<string> SeedDocumentAsync(string directory, CancellationToken cancellationToken)
    {
        _ = _fileSystem.Directory.CreateDirectory(directory);
        var document = _fileSystem.Path.Combine(directory, "opencode.json");
#if NET
        await _fileSystem.File.WriteAllTextAsync(document, "{}", cancellationToken);
#else
        cancellationToken.ThrowIfCancellationRequested();
        _fileSystem.File.WriteAllText(document, "{}");
        await Task.CompletedTask;
#endif
        return document;
    }
}
