using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks.Sources;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

/// <summary>A lightweight recipe or one enumerator's queue, tokens, pending move and first ending under the feed gate.</summary>
internal sealed class EventSubscription<T>(SharedEventFeed feed, EventSelection? selection,
    CancellationToken callToken, CancellationToken enumeratorToken, bool enumerableOnly = false) : IAsyncEnumerable<T>, IAsyncEnumerator<T>, IValueTaskSource<bool> where T : class
{
    internal const string EnumerateRecipeMessage =
        "Enumerate the returned sequence with GetAsyncEnumerator before calling MoveNextAsync.";

    private readonly Channel<T>? _queue = selection is null || enumerableOnly ? null : Channel.CreateBounded<T>(
        new BoundedChannelOptions(EventFeedBounds.SubscriberCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    private readonly List<CancellationTokenRegistration>? _leases = enumerableOnly ? null : [];
    private T? _latest;
    private readonly AfterGate _moveWork = new();
    private ManualResetValueTaskSourceCore<bool> _move = new() { RunContinuationsAsynchronously = true };
    private T? _delivered;
    private ExceptionDispatchInfo? _fault;
    private bool _pending;
    private SubscriptionEnd? _end;
    private bool _started;
    private bool _admitted;
    private bool _disposed;
    private int _moving;

    public T Current { get; private set; } = null!;

    public int RegistrationCount
    {
        get
        {
            lock (feed.Gate)
            {
                return _leases?.Count ?? 0;
            }
        }
    }

    internal int RetainedCount
    {
        get
        {
            lock (feed.Gate)
            {
                return _queue?.Reader.Count ?? (_latest is null ? 0 : 1);
            }
        }
    }

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        new EventSubscription<T>(feed, selection, callToken, cancellationToken);

    public ValueTask<bool> MoveNextAsync()
    {
        if (enumerableOnly)
        {
            throw new InvalidOperationException(EnumerateRecipeMessage);
        }

        if (Interlocked.CompareExchange(ref _moving, 1, 0) != 0)
        {
            throw new InvalidOperationException("An event enumeration cannot have concurrent moves.");
        }

        return _started ? Move() : FirstMoveAsync();
    }

    /// <summary>The settled move's outcome; reading it lets the next move begin.</summary>
    bool IValueTaskSource<bool>.GetResult(short token)
    {
        var moved = _move.GetResult(token);
        try
        {
            _fault?.Throw();
            if (moved)
            {
                Current = _delivered!;
            }

            return moved;
        }
        finally
        {
            _delivered = null;
            _fault = null;
            Volatile.Write(ref _moving, 0);
        }
    }

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _move.GetStatus(token) switch
    {
        ValueTaskSourceStatus.Succeeded when _fault is { SourceException: OperationCanceledException } => ValueTaskSourceStatus.Canceled,
        ValueTaskSourceStatus.Succeeded when _fault is not null => ValueTaskSourceStatus.Faulted,
        var status => status,
    };

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _move.OnCompleted(continuation, state, token, flags);

    public ValueTask DisposeAsync()
    {
        feed.WithGate(work =>
        {
            _disposed = true;
            DrainLocked();
            EndLocked(new SubscriptionEnd(null, PreservesBacklog: false, IsSubscriberEnding: true), work);
        });
        return default;
    }

    /// <summary>The cheap first admission check; the authoritative live-token check still runs under the gate.</summary>
    internal void Precheck()
    {
        callToken.ThrowIfCancellationRequested();
        enumeratorToken.ThrowIfCancellationRequested();
    }

    internal CancellationTokenRegistration RegisterToken(CancellationToken token) =>
        token.UnsafeRegister(static state => ((EventSubscription<T>)state!).Cancel(), this);

    internal void AdoptLocked(CancellationTokenRegistration lease, AfterGate work)
    {
        if (_end is null && !_disposed)
        {
            _leases!.Add(lease);
        }
        else
        {
            work.Add(lease.Dispose);
        }
    }

    internal void MoveLocked(AfterGate work)
    {
        // Under the gate, so the settling thread has left the previous move's core.
        _move.Reset();
        _pending = true;
        SelectLocked(offered: null, work);
        if (_pending && !_admitted)
        {
            if (feed.IsDisposed)
            {
                EndLocked(new SubscriptionEnd(FailureClassification.DisposedClient(), false, false), work);
                return;
            }

            _admitted = true;
            feed.AdmitLocked(this, work);
        }
    }

    internal bool Includes(ref Utf8JsonReader type) => selection is not null && selection.Includes(ref type);

    internal bool Includes(IEvent item) => selection is not null && selection.Includes(item.Type);

    internal void OfferLocked(T item, AfterGate work)
    {
        if (_end is not null || _disposed)
        {
            return;
        }

        if (_pending)
        {
            SelectLocked(item, work);
        }
        else if (TryObserveCancellation(out var token))
        {
            EndLocked(new SubscriptionEnd(Canceled(token), false, true), work);
        }
        else if (_queue is null)
        {
            _latest = item;
        }
        else if (!_queue.Writer.TryWrite(item))
        {
            EndLocked(new SubscriptionEnd(OpenCodeEventSubscriberOverflowException.Create(), false, true), work);
        }
    }

    internal void EndLocked(SubscriptionEnd ending, AfterGate work)
    {
        if (_end is null)
        {
            _end = ending;
            _queue?.Writer.TryComplete();
            if (!ending.PreservesBacklog)
            {
                DrainLocked();
            }

            if (_leases is { } leases)
            {
                foreach (var lease in leases)
                {
                    work.Add(lease.Dispose);
                }

                leases.Clear();
            }

            feed.RemoveLocked(this, ending, work);
        }

        if (_pending)
        {
            SelectLocked(offered: null, work);
        }
    }

    private async ValueTask<bool> FirstMoveAsync()
    {
        try
        {
            _started = true;
            Precheck();
            RegisterTokens();
        }
        catch
        {
            Volatile.Write(ref _moving, 0);
            throw;
        }

        return await Move().ConfigureAwait(false);
    }

    private ValueTask<bool> Move()
    {
        try
        {
            lock (feed.Gate)
            {
                MoveLocked(_moveWork);
            }
        }
        catch (Exception exception)
        {
            _moveWork.RecordFailure(exception);
        }
        finally
        {
            _moveWork.Run();
        }

        return new ValueTask<bool>(this, _move.Version);
    }

    private void RegisterTokens()
    {
        if (callToken.CanBeCanceled)
        {
            var lease = RegisterToken(callToken);
            feed.Adopt(this, lease);
        }

        if (enumeratorToken.CanBeCanceled && enumeratorToken != callToken)
        {
            var lease = RegisterToken(enumeratorToken);
            feed.Adopt(this, lease);
        }
    }

    private void Cancel() => feed.WithGate(work =>
    {
        if (TryObserveCancellation(out var token))
        {
            DrainLocked();
            EndLocked(new SubscriptionEnd(Canceled(token), false, true), work);
        }
    });

    private bool TryObserveCancellation(out CancellationToken token)
    {
        token = callToken.IsCancellationRequested ? callToken : enumeratorToken;
        return token.IsCancellationRequested;
    }

    private void SelectLocked(T? offered, AfterGate work)
    {
        if (!_pending)
        {
            return;
        }

        if (TryObserveCancellation(out var token))
        {
            // Settle before ending: ending resolves a pending move through this same routine.
            _pending = false;
            DrainLocked();
            EndLocked(new SubscriptionEnd(Canceled(token), false, true), work);
            FailLocked(ExceptionDispatchInfo.Capture(Canceled(token)));
        }
        else if (offered is null && TryTakeLocked(out var item))
        {
            DeliverLocked(item);
        }
        else if (_disposed || _end is not null)
        {
            _pending = false;
            if (!_disposed && _end!.Dispatch is { } dispatch)
            {
                FailLocked(dispatch);
            }
            else
            {
                _move.SetResult(false);
            }
        }
        else if (offered is not null)
        {
            DeliverLocked(offered);
        }
    }

    private void FailLocked(ExceptionDispatchInfo fault)
    {
        _fault = fault;
        _move.SetResult(false);
    }

    private void DeliverLocked(T? item)
    {
        _pending = false;
        _delivered = item;
        _move.SetResult(item is not null);
    }

    private OperationCanceledException Canceled(CancellationToken token) => selection is null
        ? new OperationCanceledException(token)
        : new OperationCanceledException(FailureClassification.CanceledMessage(FailurePhase.EventStreamRead), token);

    private bool TryTakeLocked(out T? item)
    {
        if (_queue is not null)
        {
            return _queue.Reader.TryRead(out item);
        }

        item = _latest;
        _latest = null;
        return item is not null;
    }

    private void DrainLocked()
    {
        while (TryTakeLocked(out _))
        {
            // Only SourceFault keeps unread references; every discarding trigger releases them here.
        }
    }
}
