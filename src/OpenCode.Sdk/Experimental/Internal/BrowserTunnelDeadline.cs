namespace OpenCode.Sdk.Internal;

/// <summary>Gives the server a fixed time for one answer, whatever part of it has arrived.</summary>
internal static class BrowserTunnelDeadline
{
    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> answer, TimeSpan limit, TimeProvider time, CancellationToken cancellationToken)
    {
        using var timeout = TimedCancellation.Create(limit, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await answer(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            throw cancellationToken.IsCancellationRequested
                ? FailureClassification.CallerCancellation(exception, exception.Message, cancellationToken)
                : new OpenCodeTransportException("The opencode server did not answer the browser tunnel in time.", new TimeoutException(exception.Message, exception));
        }
    }
}
