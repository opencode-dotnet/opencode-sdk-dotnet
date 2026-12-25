using OpenCode.Sdk.Tools.Generator.Binding;
using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.UnionHoistPlanData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Binding;

public sealed class AnswerReaderPolicyTests
{
    [Test]
    public async Task Apply_Should_Select_Each_Closed_Record_Inside_A_Listed_Answer()
    {
        var plan = AnswerReaderPolicy.Apply(Plan("SessionResponse"));

        await Assert.That(plan.ReaderRecords.Keys).IsEquivalentTo(["Item", "Leaf", "Root", "Variant"], CollectionOrdering.Matching);
        await Assert.That(plan.ReaderArms["IThing"]).IsEquivalentTo(["Variant"], CollectionOrdering.Matching);
        await Assert.That(plan.ReaderCallSites["Root"].Order(StringComparer.Ordinal)).IsEquivalentTo(["Items", "Leaf"], CollectionOrdering.Matching);
        await Assert.That(plan.ReaderCallSites["Variant"]).IsEquivalentTo(["Root"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Apply_Should_Leave_An_Unlisted_Answer_Alone()
    {
        var plan = AnswerReaderPolicy.Apply(Plan("WidgetResponse"));

        await Assert.That(plan.ReaderRecords).IsEmpty();
        await Assert.That(plan.ReaderArms["IThing"]).IsEmpty();
    }

    /// <summary>A dictionary of roots, which hold a list, a record, an open record, a union and a tri-state member; the union's variant leads back to the root.</summary>
    private static EmitPlan Plan(string responseTypeName)
    {
        var plan = EmitterPlanFixture.Create();
        var client = plan.Clients[0];
        var operation = client.Operations[0];
        return plan with
        {
            Models =
            [
                Record("Root", Property("items", new ListTypeReferencePlan { ElementType = Named("Item"), IsNullable = false, JsonNullRepresentation = JsonNullRepresentation.ClrNull }, true), Property("leaf", Named("Leaf", isNullable: true), false),
                    Property("open", Named("Open"), true), Property("thing", Named("IThing"), true),
                    Property("wrapped", Named("Wrapped", isNullable: true), isRequired: false, emitsOptionalWrapper: true)),
                Record("Item"), Record("Leaf"), Record("Wrapped"),
                Record("Open") with { EmitsExtensionData = true },
                Record("OpenVariant") with { EmitsExtensionData = true },
                Record("Variant", Property("root", Named("Root", isNullable: true), false)),
            ],
            Unions = [Union("IThing", Arm("Variant"), Arm("OpenVariant"), NestedArm("INested"))],
            ReaderArms = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { ["IThing"] = new HashSet<string>(StringComparer.Ordinal) },
            Clients = [client with
            {
                Operations = [operation with
                {
                    Envelope = operation.Envelope! with
                    {
                        ResponseTypeName = responseTypeName,
                        PayloadType = new DictionaryTypeReferencePlan { ValueType = Named("Root"), IsNullable = false, JsonNullRepresentation = JsonNullRepresentation.ClrNull },
                    },
                }],
            }],
        };
    }
}
