using OpenCode.Sdk.Tools.Generator.Binding.Models;

namespace OpenCode.Sdk.Tools.Generator.Binding;

/// <summary>
/// Finds the generated types only experimental operations reach: the operations of each id reach
/// them and no stable operation does, by the same derived reach the reach report uses. A type that
/// two ids reach alone has no single family to belong to, so it is refused rather than guessed.
/// What <see cref="ExperimentalParts"/> finds inside a stable operation counts as experimental.
/// </summary>
internal static class ExperimentalModelPolicy
{
    public static IReadOnlyDictionary<string, string> Collect(ReachScope scope,
        OwnershipCandidates candidates, GeneratedTypeNameInventory inventory, ExperimentalParts parts, BindingErrorCollector errors)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(errors);

        var diagnostics = scope.Clients.SelectMany(static client => client.Operations)
            .ToDictionary(static operation => operation.OperationId, static operation => operation.ExperimentalDiagnostic, StringComparer.Ordinal);
        var stable = Reach(keep: null);
        var reachedBy = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var id in diagnostics.Values.Concat(parts.Events.Values).Append(parts.MemberDiagnostic).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            foreach (var name in Reach(id).Where(name => inventory.Names.Contains(name) && !stable.Contains(name)))
            {
                if (!reachedBy.TryGetValue(name, out var ids))
                {
                    ids = [with(StringComparer.Ordinal)];
                    reachedBy.Add(name, ids);
                }

                _ = ids.Add(id);
            }
        }

        foreach (var (name, ids) in reachedBy.Where(static entry => entry.Value.Count > 1).OrderBy(static entry => entry.Key, StringComparer.Ordinal))
        {
            errors.Add(BindingErrorCategory.Curation, name,
                $"experimental-only type '{name}' is reached by multiple diagnostic ids: {string.Join(", ", ids)}");
        }

        return reachedBy.Where(static entry => entry.Value.Count is 1)
            .ToDictionary(static entry => entry.Key, static entry => entry.Value.Single(), StringComparer.Ordinal);

        // What the stable operations reach, with the operations and the parts of one id beside them.
        IReadOnlySet<string> Reach(string? keep) => ModelReachCollector.CollectSubset(scope with
        {
            Document = parts.RemoveFrom(scope.Document, keep),
            Selected = [.. scope.Selected.Where(operation => !ExperimentalRoutePolicy.IsExperimental(operation.Path)
                || (keep is not null && string.Equals(diagnostics.GetValueOrDefault(operation.OperationId), keep, StringComparison.Ordinal)))],
        }, candidates, errors);
    }
}
