using System.Collections.ObjectModel;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;

namespace OpenCode.Sdk.Tools.Generator.Binding;

internal static class RequestBodyRootNameResolver
{
    /// <summary>
    /// Every selected operation's nominal body root — inline or component-referenced — is
    /// named from its operation identity, the mechanical <c>{Subject}{Verb}Request</c> rule
    /// (public names never surface raw operation ids or dotted component spellings).
    /// </summary>
    /// <remarks>
    /// A claim renames a root only when the selected bodies and the root's own references are its
    /// sole reachable referrers. A body that is exactly a reference to a root another reachable
    /// root also references, another selected body included, makes no claim and binds as the
    /// component. Nested component dependencies stay shared.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Resolve(IReadOnlyList<SpecOperation> selected, ClaimReferrerValidator referrers)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var operation in selected)
        {
            if (operation.RequestBody?.Schema is not RefNode reference || referrers.IsShared(reference.Target, reference))
            {
                continue;
            }

            names[reference.Target] = OperationNamePolicy.RequestTypeName(operation);
        }

        return new ReadOnlyDictionary<string, string>(names);
    }
}
