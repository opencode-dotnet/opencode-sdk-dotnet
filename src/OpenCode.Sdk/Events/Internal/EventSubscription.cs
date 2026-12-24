using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks.Sources;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

/// <summary>A lightweight recipe or one enumerator's queue, tokens, pending move and first ending under the feed gate.</summary>
/// <remarks>
/// A move that finds a result is over before <see cref="MoveNextAsync"/> returns. A move that has to wait uses the
/// enumerator itself as its wait source, so a plain await allocates nothing on modern .NET. The rules of that source:
/// only the caller that holds <see cref="_moving"/> resets it, and it is reset and completed only under the feed's
/// gate, so a fast reader cannot start the next move while the completing thread is still inside it. One reader takes
/// a result: <see cref="_unread"/> names the move whose result is still there.
/// </remarks>
internal sealed class EventSubscription<T>(SharedEventFeed feed, EventSelection? selection,
    CancellationToken callToken, CancellationToken enumeratorToken, bool enumerableOnly = false) : IAsyncEnumerable<T>, IAsyncEnumerator<T>, IValueTaskSource<bool> where T : class
{
    internal const string EnumerateRecipeMessage =
        "Enumerate the returned sequence with GetAsyncEnumerator before calling MoveNextAsync.";

    /// <summary>No move has this number: a source's version is a <see cref="short"/>.</summary>
    private const int NothingUnread = int.MinValue;

    private readonly Channel<T>? _queue = selection is null || enumerableOnly ? null : Channel.CreateBounded<T>(
        new BoundedChannelOptions(EventFeedBounds.SubscriberCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    private readonly List<CancellationTokenRegistration>? _leases = enumerableOnly ? null : [];
    private readonly AfterGate _moveWork = new();
    private ManualResetValueTaskSourceCore<bool> _source = new() { RunContinuationsAsynchronously = true };
    private MoveState _move;
    private T? _delivered;
    private ExceptionDispatchInfo? _fault;
    private int _unread = NothingUnread;
    private T? _latest;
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

        try
        {
            if (!_started)
            {
                _started = true;
                Precheck();
                RegisterTokens();
            }

            return Move();
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _moving, 0);
            return FaultedAsync(ExceptionDispatchInfo.Capture(exception));
        }
    }

    bool IValueTaskSource<bool>.GetResult(short token)
    {
        // One step decides who reads: only a settled move whose result is still there has its number in this field.
        if (Interlocked.CompareExchange(ref _unread, NothingUnread, token) != token)
        {
            _ = _source.GetResult(token); // Refuses the number of another move, and of one that still waits.
            throw new InvalidOperationException("The result of an event move can be read only once.");
        }

        var moved = EndMove(out var fault);
        fault?.Throw();
        return moved;
    }

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token)
    {
        var status = _source.GetStatus(token);
        if (status is not ValueTaskSourceStatus.Succeeded || _fault is not { SourceException: var exception })
        {
            return status;
        }

        return exception is OperationCanceledException ? ValueTaskSourceStatus.Canceled : ValueTaskSourceStatus.Faulted;
    }

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
    {
        // The source completes under the feed's gate, where nothing of the caller's may run: not its context or
        // scheduler, and not the value-changed handlers that restoring its ExecutionContext calls.
        if (CallerContextContinuation.Capture(continuation, state, flags) is { } captured)
        {
            (continuation, state) = (CallerContextContinuation.Post, captured);
        }

        _source.OnCompleted(continuation, state, token, ValueTaskSourceOnCompletedFlags.None);
    }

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

    private void MoveLocked(AfterGate work)
    {
        _move = MoveState.Choosing;
        SelectLocked(offered: null, work);
        if (_move is MoveState.Choosing && !_admitted)
        {
            if (feed.IsDisposed)
            {
                EndLocked(new SubscriptionEnd(FailureClassification.DisposedClient(), false, false), work);
            }
            else
            {
                _admitted = true;
                feed.AdmitLocked(this, work);
            }
        }

        if (_move is MoveState.Choosing)
        {
            _source.Reset();
            _move = MoveState.Waiting;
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

        if (_move is not MoveState.Settled)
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

        if (_move is not MoveState.Settled)
        {
            SelectLocked(offered: null, work);
        }
    }

    /// <summary>One move after the entry checks; the live tokens are checked again under the gate.</summary>
    internal ValueTask<bool> Move()
    {
        bool waits;
        try
        {
            lock (feed.Gate)
            {
                MoveLocked(_moveWork);
                waits = _move is MoveState.Waiting;
            }
        }
        catch (Exception exception)
        {
            waits = false;
            _moveWork.RecordFailure(exception);
        }
        finally
        {
            _moveWork.Run();
        }

        if (waits)
        {
            return new ValueTask<bool>(this, _source.Version);
        }

        var moved = EndMove(out var fault);
        return fault is null ? new ValueTask<bool>(moved) : FaultedAsync(fault);
    }

    /// <summary>Takes the settled result and lets the next move begin.</summary>
    private bool EndMove(out ExceptionDispatchInfo? fault)
    {
        var item = _delivered;
        fault = _fault;
        _delivered = null;
        _fault = null;
        if (fault is null)
        {
            Current = item!; // Null only at the end, where the enumerator promises no value.
        }

        Volatile.Write(ref _moving, 0);
        return item is not null;
    }

    /// <summary>A finished move that failed: a throw inside an async method keeps the stored fault's own stack and makes a cancellation a cancelled task.</summary>
    private static async ValueTask<bool> FaultedAsync(ExceptionDispatchInfo fault)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        fault.Throw();
        return false;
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
        if (TryObserveCancellation(out var token))
        {
            // Settle before ending: ending resolves an unsettled move through this same routine.
            DrainLocked();
            SettleLocked(item: null, ExceptionDispatchInfo.Capture(Canceled(token)));
            EndLocked(new SubscriptionEnd(Canceled(token), false, true), work);
        }
        else if (offered is null && TryTakeLocked(out var item))
        {
            SettleLocked(item, fault: null);
        }
        else if (_disposed || _end is not null)
        {
            SettleLocked(item: null, _disposed ? null : _end!.Dispatch);
        }
        else if (offered is not null)
        {
            SettleLocked(offered, fault: null);
        }
    }

    private void SettleLocked(T? item, ExceptionDispatchInfo? fault)
    {
        var waited = _move is MoveState.Waiting;
        _move = MoveState.Settled;
        _delivered = item;
        _fault = fault;
        if (waited)
        {
            Volatile.Write(ref _unread, _source.Version);
            _source.SetResult(item is not null);
        }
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

    private enum MoveState
    {
        Settled,
        Choosing,
        Waiting,
    }
}
