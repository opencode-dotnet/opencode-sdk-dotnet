using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

/// <summary>One client-wide source fence, publication gate and subscription registry.</summary>
internal sealed class SharedEventFeed(IEventAttemptSource attempts, TimeProvider time, TimeSpan idleWindow,
    IEventFeedGateProbe probe) : IDisposable
{
    private readonly List<EventSubscription<IEvent>> _subscriptions = [];
    private readonly HashSet<EventSubscription<EventConnectionState>> _watchers = [];
    private readonly Dictionary<EventSource, Task> _running = [];
    private readonly EventSourceRunner _runner = new(attempts, time, idleWindow);
    private EventSource? _current;
    private IEvent? _marker;
    private EventConnectionState _state = new(EventConnectionStatus.Idle, 0, null);

    internal SharedEventFeed(Pipeline pipeline)
        : this(new EventAttemptSource(pipeline), pipeline.Connection.Time, pipeline.IdleWindow, new NoOpEventFeedGateProbe())
    {
    }

    internal Lock Gate { get; } = new();
    internal bool IsDisposed { get; private set; }

    internal int WatcherCount
    {
        get
        {
            lock (Gate)
            {
                return _watchers.Count;
            }
        }
    }

    public void ThrowIfDisposed()
    {
        lock (Gate)
        {
            if (IsDisposed)
            {
                throw FailureClassification.DisposedClient();
            }
        }
    }

    public async Task JoinAsync()
    {
        Task completion;
        lock (Gate)
        {
            completion = Task.WhenAll(_running.Values);
        }

        await completion.ConfigureAwait(false);
    }

    internal EventSource? GetCurrentSource()
    {
        lock (Gate)
        {
            return _current;
        }
    }

    public IAsyncEnumerable<IEvent> Subscribe(EventSelection selection, CancellationToken cancellationToken) =>
        new EventSubscription<IEvent>(this, selection, cancellationToken, default, enumerableOnly: true);

    public EventConnectionState GetConnectionState()
    {
        lock (Gate)
        {
            if (IsDisposed)
            {
                throw FailureClassification.DisposedClient();
            }

            return _state;
        }
    }

    public IAsyncEnumerable<EventConnectionState> Watch(CancellationToken cancellationToken) =>
        new EventStateWatcher(this, cancellationToken, default, enumerableOnly: true);

    internal void WithGate<TState>(TState state, Action<TState, AfterGate> section)
    {
        var work = new AfterGate();
        try
        {
            lock (Gate)
            {
                section(state, work);
            }
        }
        catch (Exception exception)
        {
            work.RecordFailure(exception);
        }
        finally
        {
            work.Run();
        }
    }

    internal void Adopt<T>(EventSubscription<T> subscription, CancellationTokenRegistration lease) where T : class =>
        WithGate((subscription, lease), static (state, work) => state.subscription.AdoptLocked(state.lease, work));

    internal void AdmitLocked<T>(EventSubscription<T> subscription, AfterGate work) where T : class
    {
        if (subscription is EventSubscription<IEvent> events)
        {
            _subscriptions.Add(events);
            if (_current is null)
            {
                StartLocked(work);
            }

            if (_marker is { } marker)
            {
                events.OfferLocked(marker, work);
            }
        }
        else if (subscription is EventSubscription<EventConnectionState> watcher)
        {
            _ = _watchers.Add(watcher);
            watcher.OfferLocked(_state, work);
        }
    }

    internal void RemoveLocked<T>(EventSubscription<T> subscription, SubscriptionEnd ending, AfterGate work) where T : class
    {
        if (subscription is EventSubscription<IEvent> events)
        {
            _ = _subscriptions.Remove(events);
            if (_subscriptions.Count == 0 && ending.IsSubscriberEnding)
            {
                DetachLocked(work);
            }
        }
        else if (subscription is EventSubscription<EventConnectionState> watcher)
        {
            _ = _watchers.Remove(watcher);
        }
    }

    public bool RecordAttemptStarted(EventSource source)
    {
        lock (Gate)
        {
            return !IsDisposed && ReferenceEquals(_current, source);
        }
    }

    public void RecordConnected(EventSource source, IEvent marker) => WithGate((feed: this, source, marker), static (state, work) =>
    {
        if (!state.feed.IsDisposed && ReferenceEquals(state.feed._current, state.source))
        {
            state.feed.SetStateLocked(new EventConnectionState(EventConnectionStatus.Connected, 0, null), work);
            state.feed.PublishLocked(state.marker, work);
        }
    });

    /// <summary>Delivers one event. Every event takes this path, so it captures nothing and reuses the source's work.</summary>
    public void Publish(EventSource source, IEvent item)
    {
        var work = source.PublicationWork;
        try
        {
            lock (Gate)
            {
                if (!IsDisposed && ReferenceEquals(_current, source))
                {
                    probe.OnPublication();
                    PublishLocked(item, work);
                }
            }
        }
        catch (Exception exception)
        {
            work.RecordFailure(exception);
        }
        finally
        {
            work.Run();
        }
    }

    /// <summary>
    /// Answers whether a subscription takes a frame's event, so that one nobody selected is never made. It refuses only what
    /// the real read would accept and no subscription would get: a whole, well-formed object whose every type is unselected.
    /// </summary>
    public bool Wants(ReadOnlyMemory<byte> utf8Payload)
    {
        var reader = new Utf8JsonReader(utf8Payload.Span);
        var refused = false;
        try
        {
            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return true;
            }

            // The last read finds nothing after the object, or throws.
            while (reader.Read())
            {
                if (reader.TokenType is not JsonTokenType.PropertyName)
                {
                    continue;
                }

                var isType = reader.ValueTextEquals("type"u8);
                _ = reader.Read();
                if (!isType)
                {
                    reader.Skip();
                }
                else if (IsSelected(ref reader))
                {
                    return true;
                }
                else
                {
                    refused = true;
                }
            }
        }
        catch (JsonException)
        {
            return true; // The real read reports it.
        }

        return !refused;
    }

    /// <summary>Asks under the gate, as a publication does. A type that is no plain text counts as selected: the real read judges it.</summary>
    private bool IsSelected(ref Utf8JsonReader type)
    {
        if (type.TokenType is not JsonTokenType.String || type.ValueIsEscaped || type.ValueSpan is not [> (byte)' ' and < 0x7F, ..])
        {
            return true;
        }

        lock (Gate)
        {
            foreach (var subscription in _subscriptions)
            {
                if (subscription.Includes(ref type))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void RecordDrop(EventSource source, Exception failure, int attempt) => WithGate((feed: this, source, failure, attempt), static (state, work) =>
    {
        if (!state.feed.IsDisposed && ReferenceEquals(state.feed._current, state.source))
        {
            state.feed._marker = null;
            state.feed.SetStateLocked(new EventConnectionState(EventConnectionStatus.Reconnecting, state.attempt, state.failure), work);
        }
    });

    public void RecordFault(EventSource source, Exception exception) => WithGate((feed: this, source, exception), static (state, work) =>
    {
        if (state.feed.IsDisposed || !ReferenceEquals(state.feed._current, state.source))
        {
            return;
        }

        state.feed.DetachLocked(work);
        var ending = new SubscriptionEnd(state.exception, true, false);
        foreach (var subscription in state.feed._subscriptions.ToArray())
        {
            subscription.EndLocked(ending, work);
        }
    });

    public void Dispose()
    {
        var work = new AfterGate();
        EventSource? source = null;
        try
        {
            lock (Gate)
            {
                if (IsDisposed)
                {
                    return;
                }

                IsDisposed = true;
                source = _current;
                _current = null;
                _marker = null;
                foreach (var subscription in _subscriptions.ToArray())
                {
                    subscription.EndLocked(new SubscriptionEnd(FailureClassification.DisposedClient(), false, false), work);
                }

                foreach (var watcher in _watchers.ToArray())
                {
                    watcher.EndLocked(new SubscriptionEnd(FailureClassification.DisposedClient(), false, false), work);
                }
            }
        }
        catch (Exception exception)
        {
            work.RecordFailure(exception);
        }
        finally
        {
            try
            {
                source?.Dispose();
            }
            catch (Exception exception)
            {
                work.RecordFailure(exception);
            }
            finally
            {
                work.Run();
            }
        }
    }

    private void StartLocked(AfterGate work)
    {
        var source = new EventSource();
        _current = source;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running.Add(source, completion.Task);
        void Finish(EventSource finished)
        {
            lock (Gate)
            {
                _ = _running.Remove(finished);
                completion.SetResult();
            }
        }

        if (ExecutionContext.IsFlowSuppressed())
        {
            source.Start(_runner, this, Finish);
        }
        else
        {
            using (ExecutionContext.SuppressFlow())
            {
                source.Start(_runner, this, Finish);
            }
        }

        SetStateLocked(new EventConnectionState(EventConnectionStatus.Connecting, 0, null), work);
    }

    internal void Complete(EventSource source, Task task)
    {
        var fault = task.Exception?.InnerException; // Read first: a fault nobody takes counts as observed.
        if (!RecordAttemptStarted(source))
        {
            return; // The usual end: nobody listens any more.
        }

        var failure = fault ?? (task.IsCanceled
            ? new TaskCanceledException(task)
            : new InvalidOperationException("The current event source returned without an ending."));
        RecordFault(source, failure);
    }

    private void DetachLocked(AfterGate work)
    {
        if (_current is { } source)
        {
            _current = null;
            work.Add(new StopWork(source).Run);
            _marker = null;
            SetStateLocked(new EventConnectionState(EventConnectionStatus.Idle, 0, null), work);
        }
    }

    private void PublishLocked(IEvent item, AfterGate work)
    {
        if (string.Equals(item.Type, StreamReconnect.ConnectedEventType, StringComparison.Ordinal))
        {
            _marker = item;
        }

        // An offer can remove its own subscription. Walking backwards keeps the remaining indices valid.
        for (var index = _subscriptions.Count - 1; index >= 0; index--)
        {
            var subscription = _subscriptions[index];
            if (subscription.Includes(item))
            {
                subscription.OfferLocked(item, work);
            }
        }
    }

    private void SetStateLocked(EventConnectionState state, AfterGate work)
    {
        _state = state;
        foreach (var watcher in _watchers.ToArray())
        {
            watcher.OfferLocked(state, work);
        }
    }
}
