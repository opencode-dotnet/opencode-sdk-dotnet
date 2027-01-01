namespace OpenCode.Sdk.Internal;

/// <summary>Gives plugin activation a moment before a one-shot catalog read, matching the pinned CLI.</summary>
/// <param name="client">The plugin family.</param>
/// <param name="time">The clock the plugin poll's waits run on.</param>
internal sealed class PluginWait(PluginsClient client, TimeProvider time)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan PollLimit = TimeSpan.FromSeconds(5);

    /// <summary>Polls plugins until non-empty or failed, and refuses a list that is still empty after five seconds (plugin-startup.ts:18-33).</summary>
    /// <param name="request">The query.</param>
    /// <param name="requestOptions">Options for each request.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>A task that completes when the poll ends.</returns>
    /// <exception cref="OpenCodeException">No plugin was active after five seconds.</exception>
    [SlopwatchSuppress("SW003", "The pinned CLI ends its plugin wait on any list failure and reports nothing (Effect.orElseSucceed, plugin-startup.ts:24-25); the caller's next read surfaces a real failure.")]
    public async Task WaitAsync(PluginListRequest? request, OpenCodeRequestOptions? requestOptions, CancellationToken cancellationToken)
    {
        var isEmpty = false;
        try
        {
            long? start = null;
            while ((await client.ListPluginsAsync(request, requestOptions, cancellationToken).ConfigureAwait(false)).Plugins.Count == 0)
            {
                start ??= time.GetTimestamp();
                isEmpty = time.GetElapsedTime(start.Value) > PollLimit;
                if (isEmpty)
                {
                    break;
                }

                await DelayAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OpenCodeException)
        {
            // Plugin-list failures end the wait on purpose, as the CLI's do (plugin-startup.ts:24-25).
        }

        if (isEmpty)
        {
            throw new OpenCodeException(
                "No plugins were active after 5 seconds, so a catalog read now would be incomplete. Call the wait again, or read without it.");
        }
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
#if NET
        Task.Delay(PollInterval, time, cancellationToken);
#else
        time.Delay(PollInterval, cancellationToken);
#endif
}
