using OpenCode.Sdk.Tools.Tests.RepositoryGates.Support;

namespace OpenCode.Sdk.Tools.Tests.RepositoryGates;

/// <summary>Caps the lines of code that support tests rather than test the product.</summary>
[ClassDataSource<TestSourceCorpusSession>(Shared = SharedType.PerTestSession)]
public sealed class TestInfrastructureBudgetTests(TestSourceCorpusSession session)
{
    private const int Ceiling = 37_000;
    private const int Slack = 300;

    [Test]
    public async Task TestInfrastructure_Should_Stay_Within_Its_Line_Budget()
    {
        var lines = session.Corpus.Files
            .Where(static file => file.Path.Split('/').Any(static folder => folder is "Harness" or "Support"))
            .Sum(static file => file.Text.Lines.Count);

        await Assert.That(lines).IsLessThanOrEqualTo(Ceiling)
            .Because("test infrastructure grew: delete what no product test needs, or raise the ceiling and give the reason in the pull request");
        await Assert.That(lines).IsGreaterThan(Ceiling - Slack)
            .Because("test infrastructure shrank: lower the ceiling so it cannot grow back");
    }
}
