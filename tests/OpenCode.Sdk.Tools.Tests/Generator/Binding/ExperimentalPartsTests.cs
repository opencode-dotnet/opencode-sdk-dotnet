using OpenCode.Sdk.Tools.Generator.Binding;
using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Binding;

public sealed class ExperimentalPartsTests
{
    private static readonly Dictionary<string, GroupCuration> CuratedGroups = new(StringComparer.Ordinal)
    {
        ["experimental"] = ClientGroup("Experimental", null, null, experimentalDiagnostic: "OPENCODE001"),
        ["experimental.persistentPty"] = ClientGroup("PersistentPtys", null, null, experimentalDiagnostic: "OPENCODE002"),
        ["experimental.artifacts.view"] = ClientGroup("ArtifactViews", null, null, experimentalDiagnostic: "OPENCODE003"),
    };

    [Test]
    [Arguments("experimental.space.updated", false, "/api/experimental/tuition", "experimental.tuition.list", "OPENCODE001", DisplayName = "the name says it, without any operation")]
    [Arguments("experimental.space.updated", true, "/api/experimental/tuition", "experimental.tuition.list", "OPENCODE001", DisplayName = "the name says it, and a durable event stays experimental")]
    [Arguments("experimental.reloaded", false, "/api/experimental/tuition", "experimental.tuition.list", "OPENCODE001", DisplayName = "the name says it, and it has no family")]
    [Arguments("persistent-pty.added", false, "/api/experimental/pty", "experimental.persistentPty.list", "OPENCODE002", DisplayName = "the family's own id, through another spelling")]
    [Arguments("feature-flag.updated", false, "/api/experimental/flags", "experimental.featureFlags.list", "OPENCODE001", DisplayName = "a plural family")]
    [Arguments("session.asset.added", false, "/api/experimental/session/asset", "experimental.session.asset", "OPENCODE001", DisplayName = "an operation that carries the family's whole name")]
    [Arguments("session.skill.activated", true, "/api/experimental/session/skill", "experimental.session.skill", null, DisplayName = "a durable event of an experimental family")]
    [Arguments("tui.toast.show", false, "/api/experimental/tuition", "experimental.tuition.list", null, DisplayName = "no operation of that family")]
    [Arguments("other.updated", false, "/api/experimental/other", "experimental.other.reset", null, DisplayName = "a family with a stable operation")]
    public async Task Find_Should_Decide_An_Event_By_Its_Name_And_Its_Family(string type, bool isDurable, string path, string operationId, string? expected)
    {
        var errors = new BindingErrorCollector();

        var parts = ExperimentalParts.Find(await DocumentAsync(type, isDurable, (operationId, path)), CuratedGroups, errors);

        await Assert.That(parts.Events.GetValueOrDefault(type)).IsEqualTo(expected);
        await Assert.That(errors.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Find_Should_Refuse_An_Event_Whose_Family_Has_Two_Ids()
    {
        var errors = new BindingErrorCollector();
        var document = await DocumentAsync("artifact.updated", isDurable: false,
            ("experimental.artifacts.list", "/api/experimental/artifacts"), ("experimental.artifacts.view.open", "/api/experimental/artifacts/view"));

        _ = ExperimentalParts.Find(document, CuratedGroups, errors);

        await Assert.That(errors.Snapshot().Select(static error => error.Subject)).IsEquivalentTo(["artifact.updated"], CollectionOrdering.Matching);
    }

    private static async Task<SpecDocument> DocumentAsync(string type, bool isDurable, params (string Id, string Path)[] operations)
    {
        var document = await BindingTestHost.IngestAsync(SpecScenario.Define(spec =>
        {
            spec.WithSchema("Notice", schema =>
            {
                schema.Type("object")
                    .Property("type", member => member.Type("string").Const(type), required: true)
                    .Property("data", static data => data.Type("object"), required: true);
                if (isDurable)
                {
                    schema.Property("durable", static envelope => envelope.Type("object"), required: true);
                }
            }).WithOperation("other.list", path: "/api/others", configure: static operation => operation
                .Response(200, "application/json", static schema => schema.Ref("Notice")));
            foreach (var (id, path) in operations)
            {
                spec.WithOperation(id, path: path, configure: static operation => operation
                    .Response(200, "application/json", static schema => schema.Type("object")));
            }
        }));
        return OperationGroupPolicy.Apply(document, CuratedGroups);
    }
}
