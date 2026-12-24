using System.Text;
using OpenCode.Sdk.Tools.Generator.Refresh;
using OpenCode.Sdk.Tools.Tests.Support;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tools.Tests.Packaging;

public sealed class PackWallTests
{
    /// <summary>Runs the repository's own targets on an empty project that stands where a package is about to be described.</summary>
    [Test]
    [Arguments("Pending operations: 0", null)]
    [Arguments("Pending operations: 2", "2 operation(s) are pending")]
    [Arguments("Operations that wait: 0", "declares no 'Pending operations")]
    [Arguments(null, "is missing")]
    public async Task Pack_Should_Refuse_A_Generation_That_Is_Not_Complete(string? marker, string? refusal)
    {
        var files = new RealFileSystem();
        var repository = new RepositoryRoot(files).Locate();
        var root = files.Directory.CreateTempSubdirectory("opencode-pack-wall-").FullName;
        try
        {
            files.File.Copy(files.Path.Combine(repository, "Directory.Build.targets"), files.Path.Combine(root, "wall.targets"));
            var project = files.Path.Combine(root, "wall.proj");
            await files.File.WriteAllTextAsync(project, """
                <Project>
                  <PropertyGroup><IsPackable>true</IsPackable></PropertyGroup>
                  <Target Name="GenerateNuspec" />
                  <Import Project="wall.targets" />
                </Project>
                """);
            var folder = files.Directory.CreateDirectory(files.Path.Combine(root, "src", "OpenCode.Sdk")).FullName;
            if (marker is not null)
            {
                await files.File.WriteAllTextAsync(files.Path.Combine(folder, ".generation-incomplete"), "Selected operations: 1\n" + marker + "\n");
            }

            var packed = await new CliWrapProcessRunner().RunAsync(
                "dotnet", ["msbuild", project, "-t:GenerateNuspec", "-nologo", "-nodeReuse:false"], repository, CancellationToken.None);

            await Assert.That(packed.ExitCode).IsEqualTo(refusal is null ? 0 : 1);
            await Assert.That(Encoding.UTF8.GetString(packed.StandardOutput)).Contains(refusal ?? string.Empty);
        }
        finally
        {
            files.Directory.Delete(root, recursive: true);
        }
    }
}
