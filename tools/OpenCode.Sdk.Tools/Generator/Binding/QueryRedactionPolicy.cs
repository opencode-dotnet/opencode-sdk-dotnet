using OpenCode.Sdk.Tools.Generator.Binding.Models;

namespace OpenCode.Sdk.Tools.Generator.Binding;

/// <summary>
/// A redactedQueryParameters row masks one property of a standalone, non-derived query record in
/// its <c>ToString()</c> only (ADR-0028). A record that rides the request body prints through the
/// body model, and a <c>ListRequest</c> record through the hand-written base, so the bind refuses
/// a row on either. The rows' operation and parameter checks run before the bind, in
/// <see cref="QueryParameterCurationValidator"/>; a row whose target is not bound finds nothing
/// here, because an earlier refusal or the operation's own refusal already fails the bind.
/// </summary>
internal static class QueryRedactionPolicy
{
    public static IReadOnlyList<ClientPlan> Apply(IReadOnlyList<ClientPlan> clients,
        IReadOnlyList<RedactedQueryParameterCuration> rows, BindingErrorCollector errors)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(errors);

        var bound = clients.SelectMany(static client => client.Operations)
            .ToDictionary(static operation => operation.OperationId, StringComparer.Ordinal);
        var masked = new HashSet<(string OperationId, string WireName)>();
        foreach (var row in rows)
        {
            if (!bound.TryGetValue(row.OperationId, out var operation) || operation.QueryRequest is not { } query
                || !query.Properties.Any(property => string.Equals(property.WireName, row.Parameter, StringComparison.Ordinal)))
            {
                continue;
            }

            var subject = row.OperationId + ":" + row.Parameter;
            if (query.RidesRequestBody)
            {
                errors.Add(BindingErrorCategory.Curation, subject,
                    "the query parameter rides the request body model, whose printed form this row does not change");
            }
            else if (query.DerivesFromListRequest)
            {
                errors.Add(BindingErrorCategory.Curation, subject,
                    "the query record derives from ListRequest, whose printed form this row does not change");
            }
            else
            {
                _ = masked.Add((row.OperationId, row.Parameter));
            }
        }

        return masked.Count is 0
            ? clients
            : [.. clients.Select(client => client with { Operations = [.. client.Operations.Select(operation => Mask(operation, masked))] })];
    }

    private static OperationPlan Mask(OperationPlan operation, HashSet<(string OperationId, string WireName)> masked)
    {
        if (operation.QueryRequest is not { } query
            || !query.Properties.Any(property => masked.Contains((operation.OperationId, property.WireName))))
        {
            return operation;
        }

        return operation with
        {
            QueryRequest = query with
            {
                Properties = [.. query.Properties.Select(property =>
                    masked.Contains((operation.OperationId, property.WireName)) ? property with { IsRedacted = true } : property)],
            },
        };
    }
}
