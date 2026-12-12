using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Totals a root's own cost plus every descendant's, or a child's own cost, matching
/// cost(sessionID) in packages/client/src/solid/data.ts.
/// </summary>
/// <param name="client">The sessions family.</param>
internal sealed class SessionCostTotal(SessionsClient client)
{
    /// <summary>Reads the session's own cost, adding every descendant only for a root session.</summary>
    /// <param name="session">The session client.</param>
    /// <param name="sessionId">The session identifier.</param>
    /// <param name="requestOptions">Options for each request.</param>
    /// <param name="cancellationToken">Cancels the read or traversal.</param>
    /// <returns>The session's cost total.</returns>
    public async Task<double> ReadAsync(SessionClient session, string sessionId,
        OpenCodeRequestOptions? requestOptions, CancellationToken cancellationToken)
    {
        var response = await session.GetAsync(requestOptions, cancellationToken).ConfigureAwait(false);
        var info = response.Session;
        if (info.ParentId is not null)
        {
            return info.Cost;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { sessionId, info.Id };
        return await ReadDescendantsAsync(sessionId, info.Cost, visited, requestOptions, cancellationToken).ConfigureAwait(false);
    }

    private async Task<double> ReadDescendantsAsync(string sessionId, double total, HashSet<string> visited,
        OpenCodeRequestOptions? requestOptions, CancellationToken cancellationToken)
    {
        var children = new List<SessionInfo>();
        await foreach (var child in client.EnumerateSessionsAsync(new SessionListRequest
        {
            ParentId = SessionParentFilter.Of(sessionId),
            Order = ListOrder.Descending,
            Limit = 200,
        }, requestOptions, cancellationToken).ConfigureAwait(false))
        {
            children.Add(child);
        }

        foreach (var child in children.Where(child => visited.Add(child.Id)))
        {
            total += child.Cost;
            total = await ReadDescendantsAsync(child.Id, total, visited, requestOptions, cancellationToken).ConfigureAwait(false);
        }

        return total;
    }
}
