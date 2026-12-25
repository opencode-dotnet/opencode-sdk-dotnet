using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;

namespace OpenCode.Sdk.Tools.Generator.Binding;

/// <summary>
/// What is experimental inside stable operations. A member is when it sits under upstream's
/// <c>experimental</c> key. An event is when its type starts with <c>experimental.</c>, or when its
/// family, the type without its last part, names operations that exist on experimental routes only.
/// An event of such a family that carries the <c>durable</c> envelope is not: the stored log of a
/// session keeps it, whatever becomes of the operation.
/// </summary>
/// <param name="Events">The diagnostic id of each experimental event, by event type.</param>
/// <param name="MemberDiagnostic">The id of the <c>experimental</c> group, which also covers what sits under the key of that name.</param>
internal sealed record ExperimentalParts(IReadOnlyDictionary<string, string> Events, string? MemberDiagnostic)
{
    private const string MemberKey = "experimental";
    private const string Prefix = MemberKey + ".";

    public static ExperimentalParts Find(SpecDocument document, IReadOnlyDictionary<string, GroupCuration> groups, BindingErrorCollector errors)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(errors);

        var stable = document.Operations.Where(static operation => !ExperimentalRoutePolicy.IsExperimental(operation.Path))
            .SelectMany(static operation => Levels(operation.OperationId)).ToHashSet(StringComparer.Ordinal);
        var families = document.Operations.Where(static operation => ExperimentalRoutePolicy.IsExperimental(operation.Path))
            .SelectMany(static operation => Levels(operation.OperationId).Select(level => (Level: level, operation.Group)))
            .ToLookup(static entry => entry.Level, entry => groups.GetValueOrDefault(entry.Group)?.ExperimentalDiagnostic, StringComparer.Ordinal);
        var memberDiagnostic = groups.GetValueOrDefault(MemberKey)?.ExperimentalDiagnostic;
        var events = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (type, isDurable) in document.Schemas.Values.OfType<ObjectNode>().Select(Event).OfType<(string, bool)>().Distinct())
        {
            var family = Levels(type).SkipLast(1).LastOrDefault() ?? string.Empty;
            if (!type.StartsWith(Prefix, StringComparison.Ordinal) && (isDurable || stable.Contains(family) || !families.Contains(family)))
            {
                continue;
            }

            string[] ids = [.. families[family].OfType<string>().Distinct(StringComparer.Ordinal)];
            if (ids.Length > 1)
            {
                errors.Add(BindingErrorCategory.Curation, type, $"experimental event '{type}' belongs to operations with different diagnostic ids: {string.Join(", ", ids)}");
            }
            else if ((ids.SingleOrDefault() ?? memberDiagnostic) is { } id)
            {
                events.Add(type, id);
            }
            else
            {
                errors.Add(BindingErrorCategory.Curation, type, $"experimental event '{type}' needs the diagnostic id of its operations' group", BindingErrorKind.MissingRow);
            }
        }

        return new ExperimentalParts(events, memberDiagnostic);
    }

    /// <summary>The document without these parts, except those of the id to keep.</summary>
    public SpecDocument RemoveFrom(SpecDocument document, string? keep)
    {
        ArgumentNullException.ThrowIfNull(document);
        var removesMember = MemberDiagnostic is not null && !string.Equals(MemberDiagnostic, keep, StringComparison.Ordinal);
        return document with
        {
            Schemas = document.Schemas.ToDictionary(static entry => entry.Key, entry => entry.Value switch
            {
                ObjectNode node when removesMember => node with { Properties = [.. node.Properties.Where(static property => property.Name is not MemberKey)] },
                UnionNode union => union with { Branches = [.. union.Branches.Where(branch => !IsRemovedEvent(branch))] },
                var other => other,
            }, StringComparer.Ordinal),
        };

        bool IsRemovedEvent(SchemaNode branch) =>
            branch is RefNode reference && document.Schemas.GetValueOrDefault(reference.Target) is ObjectNode node && Event(node) is { } found
            && Events.TryGetValue(found.Type, out var id) && !string.Equals(id, keep, StringComparison.Ordinal);
    }

    /// <summary>The model with its id, or with its experimental members marked when it carries none.</summary>
    public ModelPlan Mark(ModelPlan model, string? diagnostic)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model switch
        {
            _ when diagnostic is not null => model with { ExperimentalDiagnostic = diagnostic },
            ObjectModelPlan record => record with
            {
                Properties = [.. record.Properties.Select(property => property.WireName is MemberKey ? property with { ExperimentalDiagnostic = MemberDiagnostic } : property)],
            },
            EnumModelPlan values => values with
            {
                Values = [.. values.Values.Select(value => value with { ExperimentalDiagnostic = Events.GetValueOrDefault(value.WireValue) })],
            },
            _ => model,
        };
    }

    private static (string Type, bool IsDurable)? Event(ObjectNode node) =>
        node.LiteralMarkers.FirstOrDefault(static marker => marker.PropertyName is "type")?.Value is { } type
        && type.Contains('.', StringComparison.Ordinal) && node.Properties.Any(static property => property.Name is "data")
            ? (type, node.Properties.Any(static property => property.Name is "durable"))
            : null;

    /// <summary>
    /// The names an operation or an event answers to, one for each level of its id, in one spelling:
    /// <c>persistentPty</c> is <c>persistent-pty</c>, and <c>artifacts</c> is <c>artifact</c>.
    /// </summary>
    private static string[] Levels(string id)
    {
        var segments = (id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : id).Split('.')
            .Select(static segment => segment.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant().TrimEnd('S')).ToArray();
        return [.. segments.Select((_, index) => string.Join('.', segments.Take(index + 1)))];
    }
}
