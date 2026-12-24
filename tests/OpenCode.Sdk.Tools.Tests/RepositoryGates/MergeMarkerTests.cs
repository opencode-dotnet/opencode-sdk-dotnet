using System.Text;
using OpenCode.Sdk.Tools.Generator.Refresh;
using OpenCode.Sdk.Tools.Tests.Support;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tools.Tests.RepositoryGates;

public sealed class MergeMarkerTests
{
    /// <summary>Neither the build nor a formatter reads Markdown, and a rebase has left markers in the CHANGELOG once.</summary>
    [Test]
    public async Task Tracked_Text_Files_Should_Carry_No_Merge_Conflict_Marker()
    {
        var root = new RepositoryRoot(new RealFileSystem()).Locate();

        // Every conflict has both of these lines. The line of equals signs between them also underlines a Markdown heading.
        var found = await new CliWrapProcessRunner().RunAsync("git", ["grep", "-nIE", "^(<{7}|>{7}) "], root, CancellationToken.None);

        await Assert.That(Encoding.UTF8.GetString(found.StandardOutput)).IsEmpty();
        // Git says 1 for "nothing found", and anything above it for a search that did not run.
        await Assert.That(found.ExitCode).IsEqualTo(1);
    }
}
