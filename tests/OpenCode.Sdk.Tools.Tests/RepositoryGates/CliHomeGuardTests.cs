using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenCode.Sdk.Tools.Tests.RepositoryGates.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tools.Tests.RepositoryGates;

[ClassDataSource<TestSourceCorpusSession>(Shared = SharedType.PerTestSession)]
public sealed class CliHomeGuardTests(TestSourceCorpusSession session)
{
    [Test]
    public async Task Test_Helpers_Should_Keep_The_Existing_Dotnet_Cli_Home()
    {
        // The guard's own lookup is the only use. A new literal needs an isolation review
        // and a test of the final child's opt-out, even if the parent already opted out.
        var sites = (from file in session.Corpus.Files
                     from region in file.Regions
                     from literal in CSharpSourceReader.Nodes(region).OfType<LiteralExpressionSyntax>()
                     where string.Equals(literal.Token.ValueText, "DOTNET_CLI_HOME", StringComparison.OrdinalIgnoreCase)
                     select file.Path).ToArray();

        await Assert.That(sites).IsEquivalentTo(["tests/OpenCode.Sdk.Tools.Tests/RepositoryGates/CliHomeGuardTests.cs"],
            CollectionOrdering.Matching).Because(string.Join(", ", sites));
    }
}
