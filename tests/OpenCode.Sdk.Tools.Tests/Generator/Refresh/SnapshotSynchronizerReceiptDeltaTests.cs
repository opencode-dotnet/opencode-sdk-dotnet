using OpenCode.Sdk.Tools.Generator.Refresh;
using OpenCode.Sdk.Tools.Generator.Refresh.Models;
using OpenCode.Sdk.Tools.Tests.Generator.Refresh.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tools.Tests.Generator.Refresh;

public sealed class SnapshotSynchronizerReceiptDeltaTests
{
    private const string OtherCommit = "fedcba9876543210fedcba9876543210fedcba98";
    private const string PairDigest = "53457b01758bedb579e3155703831afdf6b5dbd9afa3e9fc708f1ce19cfacbd3";

    private static readonly byte[] Pair = RefreshScenarioData.DocumentBytes(spec => spec
        .WithOperation("v2.alpha.get", path: "/api/alpha")
        .WithOperation("v2.beta.get", path: "/api/beta"));

    private static readonly byte[] AlphaOnly = RefreshScenarioData.DocumentBytes(spec => spec
        .WithOperation("v2.alpha.get", path: "/api/alpha"));

    private static readonly byte[] Triple = RefreshScenarioData.DocumentBytes(spec => spec
        .WithOperation("v2.alpha.get", path: "/api/alpha")
        .WithOperation("v2.beta.get", path: "/api/beta")
        .WithOperation("v2.gamma.get", path: "/api/gamma"));

    private static readonly string[] LastAdded = ["v2.beta.get", "v2.alpha.get"];
    private static readonly string[] LastRemoved = ["v2.omega.get"];
    private static readonly SnapshotReceipt CommittedReceipt = RefreshScenarioData.Receipt(Pair) with
    {
        AddedOperations = LastAdded,
        RemovedOperations = LastRemoved,
    };

    [Test]
    [Arguments("v2.0.30", "refs/tags/v2.0.30", "v2.0.30")]
    [Arguments(RefreshScenarioData.Commit, "", null)]
    public async Task Prepare_Should_Carry_The_Committed_Delta_For_The_Same_Commit(string reference, string symbolic, string? tag)
    {
        using var scenario = await ArrangeAsync(Pair, reference, symbolic);

        var outcome = await scenario.Synchronizer.PrepareAsync(reference, CancellationToken.None);

        await Assert.That(outcome.Receipt.AddedOperations).IsEquivalentTo(LastAdded, CollectionOrdering.Matching);
        await Assert.That(outcome.Receipt.RemovedOperations).IsEquivalentTo(LastRemoved, CollectionOrdering.Matching);
        await Assert.That(outcome.Receipt.ReleaseTag).IsEqualTo(tag);
        await Assert.That(outcome.CarriedOperationDelta).IsTrue();
    }

    [Test]
    public async Task Prepare_Should_Carry_The_Delta_When_The_Source_Watch_Changes()
    {
        var old = RefreshScenarioData.Watched("old.ts", "old anchor", "old anchor");
        var current = RefreshScenarioData.Watched("new.ts", "new anchor", "new anchor");
        using var scenario = await ArrangeAsync(Pair, watched: current);
        await scenario.SeedAcceptedReceiptAsync(CommittedReceipt with
        {
            WatchedSources = [RefreshScenarioData.Observation(old, old.Sha256, anchorMatched: true)],
        });
        await scenario.FileSystem.File.WriteAllTextAsync(SnapshotPaths.SourceWatch, RefreshScenarioData.Serialize(RefreshScenarioData.Watch(2, current)));

        var outcome = await scenario.Synchronizer.PrepareAsync("origin/v2", CancellationToken.None);

        await Assert.That(outcome.Receipt.AddedOperations).IsEquivalentTo(LastAdded, CollectionOrdering.Matching);
        await Assert.That(outcome.Receipt.RemovedOperations).IsEquivalentTo(LastRemoved, CollectionOrdering.Matching);
        await Assert.That(outcome.Receipt.WatchedSources.Select(static source => source.Path))
            .IsEquivalentTo([current.Path], CollectionOrdering.Matching);
        await Assert.That(outcome.CarriedOperationDelta).IsTrue();
    }

    [Test]
    [Arguments("{", "is invalid:")]
    [Arguments("null", "cannot be JSON null")]
    [Arguments("digest", "changed")]
    public async Task Prepare_Should_Refuse_An_Unusable_Committed_Receipt_Without_Overwriting_The_Candidate(string variation, string diagnostic)
    {
        using var scenario = await ArrangeAsync(Pair);
        var fs = scenario.FileSystem;
        if (variation == "digest")
        {
            await scenario.SeedAcceptedReceiptAsync(RefreshScenarioData.WithStatistic(CommittedReceipt, "digest"));
        }
        else
        {
            await fs.File.WriteAllTextAsync(SnapshotPaths.CommittedReceipt, variation);
        }

        var directory = fs.Path.Combine(SnapshotPaths.ScratchRoot, RefreshScenarioData.Commit);
        _ = fs.Directory.CreateDirectory(directory);
        var documentPath = fs.Path.Combine(directory, "openapi.json");
        var receiptPath = fs.Path.Combine(directory, "receipt.json");
        byte[] document = [1, 2, 3];
        byte[] receipt = [4, 5, 6];
        await fs.File.WriteAllBytesAsync(documentPath, document);
        await fs.File.WriteAllBytesAsync(receiptPath, receipt);

        var exception = await scenario.PrepareRefusalAsync();

        await Assert.That(exception.Message).Contains(diagnostic);
        if (variation == "digest")
        {
            await Assert.That(exception.Message).Contains(SnapshotPaths.CommittedReceipt);
            await Assert.That(exception.Message).Contains(PairDigest);
        }
        await Assert.That(await fs.File.ReadAllBytesAsync(documentPath)).IsEquivalentTo(document, CollectionOrdering.Matching);
        await Assert.That(await fs.File.ReadAllBytesAsync(receiptPath)).IsEquivalentTo(receipt, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(true, true)]
    [Arguments(false, false)]
    [Arguments(false, true)]
    public async Task Prepare_Should_Compute_A_Changed_Operation_Set_Without_Reading_The_Receipt(bool addOnly, bool malformed)
    {
        using var scenario = await ArrangeAsync(addOnly ? Triple : AlphaOnly);
        if (malformed)
        {
            await scenario.FileSystem.File.WriteAllTextAsync(SnapshotPaths.CommittedReceipt, "{");
        }

        var outcome = await scenario.Synchronizer.PrepareAsync("origin/v2", CancellationToken.None);

        if (addOnly)
        {
            await Assert.That(outcome.Receipt.AddedOperations).IsEquivalentTo(["v2.gamma.get"], CollectionOrdering.Matching);
            await Assert.That(outcome.Receipt.RemovedOperations).IsEmpty();
        }
        else
        {
            await Assert.That(outcome.Receipt.AddedOperations).IsEmpty();
            await Assert.That(outcome.Receipt.RemovedOperations).IsEquivalentTo(["v2.beta.get"], CollectionOrdering.Matching);
        }
        await Assert.That(outcome.CarriedOperationDelta).IsFalse();
    }

    [Test]
    public async Task Prepare_Should_Not_Carry_The_Delta_From_A_Different_Commit()
    {
        using var scenario = await ArrangeAsync(Pair);
        await scenario.SeedAcceptedReceiptAsync(CommittedReceipt with { UpstreamCommit = OtherCommit });

        var outcome = await scenario.Synchronizer.PrepareAsync("origin/v2", CancellationToken.None);

        await Assert.That(outcome.Receipt.AddedOperations).IsEmpty();
        await Assert.That(outcome.Receipt.RemovedOperations).IsEmpty();
        await Assert.That(outcome.CarriedOperationDelta).IsFalse();
    }

    [Test]
    public async Task Prepare_Should_Allow_An_Unchanged_Operation_Set_Without_A_Committed_Receipt()
    {
        using var scenario = await ArrangeAsync(Pair);
        scenario.FileSystem.File.Delete(SnapshotPaths.CommittedReceipt);
        await scenario.FileSystem.File.WriteAllBytesAsync(SnapshotPaths.AcceptedDocument, Pair);

        var outcome = await scenario.Synchronizer.PrepareAsync("origin/v2", CancellationToken.None);

        await Assert.That(outcome.Receipt.AddedOperations).IsEmpty();
        await Assert.That(outcome.Receipt.RemovedOperations).IsEmpty();
        await Assert.That(outcome.CarriedOperationDelta).IsFalse();
    }

    private static async Task<RefreshScenario> ArrangeAsync(byte[] candidate, string reference = "origin/v2",
        string symbolic = "refs/remotes/origin/v2", WatchedSource? watched = null)
    {
        var scenario = await RefreshScenario.CreateAsync();
        await scenario.SeedAcceptedReceiptAsync(CommittedReceipt, Pair);
        var runner = scenario.ExpectReference(candidate, reference, symbolic);
        if (watched is not null)
        {
            _ = runner.Expect("git", ["show", $"{RefreshScenarioData.Commit}:{watched.Path}"],
                scenario.FileSystem.Path.GetFullPath(SnapshotPaths.Submodule), ScriptedProcessRunner.Ok(watched.Behaviors[0].Anchor.Text));
        }
        scenario.ExpectUnpatchedGeneration(candidate);
        return scenario;
    }
}
