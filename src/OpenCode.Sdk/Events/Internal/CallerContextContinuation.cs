using System.Threading.Tasks.Sources;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Takes a caller's continuation back to where the caller awaited, from a thread that holds no lock. The framework's
/// own source captures the caller's <see cref="ExecutionContext"/> and its <see cref="SynchronizationContext"/> or
/// <see cref="TaskScheduler"/>, and restores them when it runs.
/// </summary>
internal sealed class CallerContextContinuation
{
    private ManualResetValueTaskSourceCore<bool> _relay;

    private CallerContextContinuation(ManualResetValueTaskSourceCore<bool> relay) => _relay = relay;

    /// <summary>Gets the continuation that posts a captured one, which is its state.</summary>
    public static Action<object?> Post { get; } = static state => ((CallerContextContinuation)state!)._relay.SetResult(result: true); // Registered only with an instance.

    /// <summary>Captures what the flags ask for; null when that is nothing, as for a plain await without a context or scheduler.</summary>
    public static CallerContextContinuation? Capture(Action<object?> continuation, object? state, ValueTaskSourceOnCompletedFlags flags)
    {
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            flags &= ~ValueTaskSourceOnCompletedFlags.UseSchedulingContext;
        }

        if (flags is ValueTaskSourceOnCompletedFlags.None)
        {
            return null;
        }

        var relay = new ManualResetValueTaskSourceCore<bool>();
        relay.OnCompleted(continuation, state, relay.Version, flags);
        return new CallerContextContinuation(relay);
    }
}
