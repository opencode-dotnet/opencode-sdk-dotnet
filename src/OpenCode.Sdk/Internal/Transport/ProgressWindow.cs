namespace OpenCode.Sdk.Internal;

/// <summary>
/// The progress window one exchange runs under: a token linked over the exchange's tokens, which a timer
/// on the pipeline's clock cancels when the window passes with no restart. The send and each
/// buffered read restart it as they progress, so a slow exchange that keeps moving survives and a
/// stalled one is interrupted. The window keeps its own deadline, and the timer cancels only when
/// that deadline has passed: a callback already queued when the window was restarted or stopped
/// finds the deadline moved and waits out the rest, or finds no deadline and does nothing.
/// Knowledge source: BCL-derived — the timer cancels the source the way
/// <c>Microsoft.Bcl.TimeProvider</c>'s <c>CreateCancellationTokenSource</c> does, because a linked
/// source's own <c>CancelAfter</c> always runs on the system timer.
/// </summary>
internal sealed class ProgressWindow : IDisposable
{
    private const long NoDeadline = long.MaxValue;

    private readonly Lock _gate = new();
#if NET
    private readonly CancellationTokenSource _source = new();
    private CancellationTokenRegistration _callerLink;
    private CancellationTokenRegistration _lifetimeLink;
#else
    /// <summary>Stands in until <see cref="Begin"/> links a source of the window's own; nothing cancels it.</summary>
    private static readonly CancellationTokenSource Unlinked = new();
    private CancellationTokenSource _source = Unlinked;
#endif
    private readonly ITimer _timer;
    private readonly TimeProvider _time;
    private TimeSpan _length;
    private long _deadline = NoDeadline;

    /// <summary>Creates a window over the caller's token; it is armed by the first <see cref="Restart()"/>.</summary>
    /// <param name="length">How long the exchange may go without progress.</param>
    /// <param name="time">The clock the window runs on.</param>
    /// <param name="callerToken">The caller's token, which cancels the window's token too.</param>
    public ProgressWindow(TimeSpan length, TimeProvider time, CancellationToken callerToken)
        : this(time) =>
        Begin(length, callerToken, CancellationToken.None);

    /// <summary>Creates a window that <see cref="Begin"/> links to its first exchange.</summary>
    /// <param name="time">The clock the window runs on.</param>
    public ProgressWindow(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);

        _time = time;

#if NET
        // The window can go on to other calls, so its timer must not keep the execution context of the one that made it. Downlevel it
        // serves one, and suppressing the flow would copy the context for each.
        if (ExecutionContext.IsFlowSuppressed())
        {
            _timer = CreateTimer();
        }
        else
        {
            using (ExecutionContext.SuppressFlow())
            {
                _timer = CreateTimer();
            }
        }
#else
        _timer = CreateTimer();
#endif

        ITimer CreateTimer() =>
            time.CreateTimer(static state => (state as ProgressWindow)?.OnTimer(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Links a new or cleared window to an exchange; it is armed by the first <see cref="Restart()"/>.</summary>
    /// <param name="length">How long the exchange may go without progress.</param>
    /// <param name="callerToken">The caller's token, which cancels the window's token too.</param>
    /// <param name="lifetimeToken">The client lifetime token, which cancels the window's token too.</param>
    public void Begin(TimeSpan length, CancellationToken callerToken, CancellationToken lifetimeToken)
    {
        _length = length;
#if NET
        _callerLink = callerToken.UnsafeRegister(static state => Cancel(((ProgressWindow)state!)._source), this);
        _lifetimeLink = lifetimeToken.UnsafeRegister(static state => Cancel(((ProgressWindow)state!)._source), this);
#else
        _source = CancellationTokenSource.CreateLinkedTokenSource(callerToken, lifetimeToken);
#endif
    }

    /// <summary>Clears the window for another exchange; false when it was canceled, and downlevel, where a source cannot drop what a transport registered.</summary>
    public bool TryReset()
    {
        Stop();
#if NET
        Unlink();
        return _source.TryReset();
#else
        return false;
#endif
    }

    /// <summary>Gets the token network I/O runs under: canceled by a linked token or by the window passing.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>Gets whether a linked token or the window has interrupted the exchange.</summary>
    public bool IsCancellationRequested => _source.IsCancellationRequested;

    /// <summary>Starts the window again from now; a no-op once the window is disposed.</summary>
    public void Restart() => Restart(_length);

    /// <summary>Starts the window again from now with a length of its own, for this run only; a no-op once disposed.</summary>
    /// <param name="length">How long the exchange may go without progress this time.</param>
    public void Restart(TimeSpan length)
    {
        lock (_gate)
        {
            _deadline = length == Timeout.InfiniteTimeSpan ? NoDeadline : _time.GetTimestamp() + ToTimestamp(length);
            _ = _timer.Change(length, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops the window without cancelling it, until the next <see cref="Restart()"/>; a no-op once disposed.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _deadline = NoDeadline;
            _ = _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
#if NET
        Unlink();
#endif
        _timer.Dispose();
        _source.Dispose();
    }

#if NET
    /// <summary>Waits for a link that is canceling right now, so afterwards no token of this exchange can reach the source.</summary>
    private void Unlink()
    {
        _callerLink.Dispose();
        _lifetimeLink.Dispose();

        // A disposed registration still refers to the source it was on, which belongs to the caller.
        _callerLink = default;
        _lifetimeLink = default;
    }
#endif

    /// <summary>
    /// Cancels once the deadline has passed. A callback that runs for a deadline since moved later
    /// re-arms the timer for what is left of it; one that runs after a stop does nothing.
    /// </summary>
    private void OnTimer()
    {
        lock (_gate)
        {
            if (_deadline == NoDeadline)
            {
                return;
            }

            var remaining = _deadline - _time.GetTimestamp();
            if (remaining > 0)
            {
                _ = _timer.Change(FromTimestamp(remaining), Timeout.InfiniteTimeSpan);
                return;
            }

            _deadline = NoDeadline;
            Cancel(_source);
        }
    }

    private long ToTimestamp(TimeSpan length) =>
        (long)Math.Ceiling(length.Ticks * ((double)_time.TimestampFrequency / TimeSpan.TicksPerSecond));

    private TimeSpan FromTimestamp(long timestamp) =>
        TimeSpan.FromTicks((long)Math.Ceiling(timestamp * ((double)TimeSpan.TicksPerSecond / _time.TimestampFrequency)));

    /// <summary>
    /// Cancels the window's source. A timer callback already in flight when the window is disposed
    /// finds the source disposed; the exchange is over by then, so there is nothing left to cancel.
    /// </summary>
    [SlopwatchSuppress("SW003", "An in-flight timer can reach a source the completed exchange already disposed; disposal is observed by the owning exchange, which has no remaining work to cancel.")]
    private static void Cancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The owning exchange has already observed disposal and has no remaining work to cancel.
        }
    }
}
