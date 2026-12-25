using OpenCode.Sdk.Tools.Generator.Binding.Models;

namespace OpenCode.Sdk.Tools.Generator.Binding;

/// <summary>Adds the readers of the small answers that a waiting program asks for again and again: a list of answers, and a rule for what is inside them. The same rule serves the records that a large answer holds many times.</summary>
internal static class AnswerReaderPolicy
{
    private static readonly string[] Answers =
        ["ExperimentalJobListResponse", "ServerInfoResponse", "SessionActiveResponse", "SessionInboxListResponse", "SessionResponse"];

    /// <summary>A configuration names the price of each model as one record or a list, so without a reader the serializer starts again for every model.</summary>
    private static readonly string[] Records = ["ConfigModelCost"];

    /// <summary>Selects each closed record that the listed answers reach, through members, items and union variants alike.</summary>
    public static EmitPlan Apply(EmitPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var records = plan.Models.OfType<ObjectModelPlan>().Where(static model => !model.EmitsExtensionData).ToDictionary(static model => model.Name, StringComparer.Ordinal);
        var unions = plan.Unions.ToDictionary(static union => union.Name, StringComparer.Ordinal);
        var readers = new SortedDictionary<string, ObjectModelPlan>(plan.ReaderRecords.ToDictionary(StringComparer.Ordinal), StringComparer.Ordinal);
        var arms = plan.ReaderArms.ToDictionary(StringComparer.Ordinal);
        var callSites = plan.ReaderCallSites.ToDictionary(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Queue<string>(plan.Clients.SelectMany(static client => client.Operations).Select(static operation => operation.Envelope)
            .Where(static envelope => envelope?.PayloadType is not null && Answers.Contains(envelope.ResponseTypeName, StringComparer.Ordinal))
            .Select(static envelope => TypeReferenceNamePolicy.HeldName(envelope!.PayloadType!)).OfType<string>().Concat(Records));
        while (waiting.TryDequeue(out var name))
        {
            if (!visited.Add(name))
            {
                continue;
            }

            if (unions.TryGetValue(name, out var union))
            {
                var variants = union.Variants.Where(variant => !variant.IsNestedUnion && records.ContainsKey(variant.TypeName)).Select(static variant => variant.TypeName).ToArray();
                arms[name] = arms[name].Concat(variants).ToHashSet(StringComparer.Ordinal);
                Array.ForEach(variants, waiting.Enqueue);
            }
            else if (records.TryGetValue(name, out var record))
            {
                readers[name] = record;
                var members = record.Properties.Where(static property => !property.EmitsOptionalWrapper && TypeReferenceNamePolicy.HeldName(property.Type) is not null).ToArray();
                Array.ForEach(members, member => waiting.Enqueue(TypeReferenceNamePolicy.HeldName(member.Type)!));
                callSites[name] = members.Where(member => records.ContainsKey(TypeReferenceNamePolicy.HeldName(member.Type)!)).Select(static member => member.Name)
                    .Concat(callSites.GetValueOrDefault(name) ?? new HashSet<string>(StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
            }
        }

        return plan with { ReaderRecords = readers, ReaderArms = arms, ReaderCallSites = callSites };
    }
}
