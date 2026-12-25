using System.Collections.Concurrent;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Events.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Events;

/// <summary>A move that has to wait uses its enumerator as the wait source. These are the rules of that source.</summary>
public sealed class EventSubscriptionWaitTests
{
    [Test]
    [Arguments("context")]
    [Arguments("scheduler")]
    [Arguments("neither")]
    public async Task A_Waiting_Move_Should_Continue_Outside_The_Gate_Where_Its_Caller_Awaited(string caller)
    {
        await using var scenario = new SharedEventFeedScenario();
        await using var events = await scenario.AdmitAsync("M");
        // The publishing thread settles the move under the gate, so nothing of the caller's may run on it.
        var postedBy = new ConcurrentQueue<Thread>();
        void Observe() => postedBy.Enqueue(Thread.CurrentThread);
        var context = new ObservedContext(Observe);
        var scheduler = new ObservedScheduler(Observe);
        var flow = new AsyncLocal<string?>();
        async Task<(bool InContext, bool OnScheduler, string? Flow)> MoveAsync()
        {
            flow.Value = caller;
            _ = await events.MoveNextAsync();
            return (SynchronizationContext.Current == context, TaskScheduler.Current == scheduler, flow.Value);
        }

        // The outer task ends at the await, so the move waits before the event is published.
        var moving = await Task.Factory.StartNew(
            () => caller is "context" ? context.Run(MoveAsync) : MoveAsync(),
            CancellationToken.None, TaskCreationOptions.None, caller is "scheduler" ? scheduler : TaskScheduler.Default);
        await Assert.That(moving.IsCompleted).IsFalse();
        await PublishAsync(scenario, out var publisher);
        var resumed = await moving.WaitAsync(HangGuard.Bound);

        await Assert.That(resumed).IsEqualTo((caller is "context", caller is "scheduler", caller));
        await Assert.That(postedBy).DoesNotContain(publisher);
        await Assert.That(postedBy.IsEmpty).IsEqualTo(caller is "neither");
        await Assert.That(events.Current.Id).IsEqualTo("E1");
    }

    /// <summary>
    /// An <c>await</c> restores its own <see cref="ExecutionContext"/>; a direct registration asks the source to do it.
    /// Restoring runs the value-changed handlers of the caller, so it must not happen on the publishing thread either.
    /// </summary>
    [Test]
    public async Task A_Direct_Continuation_Should_Keep_The_Callers_Flow_Without_Restoring_It_Under_The_Gate()
    {
        await using var scenario = new SharedEventFeedScenario();
        await using var events = await scenario.AdmitAsync("M");
        var changedBy = new ConcurrentQueue<Thread>(); // Nothing disposable: the runtime can add to it after the test.
        var flow = new AsyncLocal<string?>(_ => changedBy.Enqueue(Thread.CurrentThread));
        var seen = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Run(() =>
        {
            flow.Value = "caller";
            new RepeatableRead(events.MoveNextAsync()).OnCompleted(() => seen.SetResult(flow.Value));
        });
        await PublishAsync(scenario, out var publisher);

        await Assert.That(await seen.Task.WaitAsync(HangGuard.Bound)).IsEqualTo("caller");
        await Assert.That(changedBy).DoesNotContain(publisher);
    }

    /// <summary>
    /// The dangerous window: the first result is read, the next move has begun and stands before the gate, so the source
    /// still holds the old move. A second read there must not end the move that has begun.
    /// </summary>
    [Test]
    public async Task A_Result_Should_Be_Read_Once_And_Stay_In_The_Source_Until_The_Next_Move_Has_The_Gate()
    {
        await using var scenario = new SharedEventFeedScenario();
        await using var events = await scenario.AdmitAsync("M");
        var first = new RepeatableRead(events.MoveNextAsync());
        scenario.Feed.Publish(scenario.Feed.GetCurrentSource()!, SharedEventFeedScenario.Event("E1"));
        AssertMoveRefused(events); // The result is not read yet.
        await Assert.That(await first.ReadAsync()).IsTrue();

        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = DedicatedThread.Run(() => scenario.Feed.WithGate((held, release), static (gate, _) =>
        {
            gate.held.Set();
            gate.release.Wait();
        }));
        Task<bool>? next = null;
        var moving = Task.CompletedTask;
        try
        {
            held.Wait();
            moving = DedicatedThread.Run(() => next = events.MoveNextAsync().AsTask(), out var mover);
            // It has no other wait, so WaitSleepJoin proves that the move stands before the gate.
            await Task.Run(async () =>
            {
                while (!mover.ThreadState.HasFlag(ThreadState.WaitSleepJoin))
                {
                    await Task.Yield();
                }
            }).WaitAsync(HangGuard.Bound);
            await Assert.That(first.IsCompleted).IsTrue();
            _ = await Assert.That(first.ReadAsync).Throws<InvalidOperationException>();
            AssertMoveRefused(events);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(holder, moving).WaitAsync(HangGuard.Bound);
        }

        await scenario.PublishAsync("E2");
        await Assert.That(await next!.WaitAsync(HangGuard.Bound)).IsTrue();
        _ = await Assert.That(first.ReadAsync).Throws<InvalidOperationException>();
        await Assert.That(events.Current.Id).IsEqualTo("E2");
    }

    [Test]
    public async Task A_Waiting_Move_Should_End_As_A_Cancelled_Or_A_Failed_Task()
    {
        using var caller = new CancellationTokenSource();
        await using var scenario = new SharedEventFeedScenario();
        await using var canceled = await scenario.AdmitAsync("M", caller.Token);
        await using var failed = await scenario.AdmitAsync("M");
        var canceling = EventStreamSteps.PendingNext(canceled);
        var failing = EventStreamSteps.PendingNext(failed);
        var failure = new InvalidOperationException("source");

        await caller.CancelOnWorkerAsync();
        await scenario.FaultAsync(failure);
        await Task.WhenAny(Task.WhenAll(canceling, failing)).WaitAsync(HangGuard.Bound);

        await Assert.That(canceling.Status).IsEqualTo(TaskStatus.Canceled);
        await Assert.That(failing.Status).IsEqualTo(TaskStatus.Faulted);
        await Assert.That(failing.Exception!.InnerException).IsSameReferenceAs(failure);
    }

    /// <summary>Publishes one event on a thread that does nothing else.</summary>
    private static Task PublishAsync(SharedEventFeedScenario scenario, out Thread publisher) => DedicatedThread.Run(
        () => scenario.Feed.Publish(scenario.Feed.GetCurrentSource()!, SharedEventFeedScenario.Event("E1")),
        out publisher).WaitAsync(HangGuard.Bound, CancellationToken.None);

    private static void AssertMoveRefused(EventSubscription<IEvent> events)
    {
        try
        {
            _ = events.MoveNextAsync().AsTask();
        }
        catch (InvalidOperationException exception) when (exception.Message is "An event enumeration cannot have concurrent moves.")
        {
            return;
        }

        throw new InvalidOperationException("A second move began.");
    }

    /// <summary>Reads one <see cref="ValueTask{TResult}"/> more than once on purpose.</summary>
    private sealed class RepeatableRead(ValueTask<bool> move)
    {
        public bool IsCompleted => move.IsCompleted;

        public async Task<bool> ReadAsync() => await move;

        public void OnCompleted(Action continuation) => move.GetAwaiter().OnCompleted(continuation);
    }

    private sealed class ObservedContext(Action onPost) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            onPost();
            _ = ThreadPool.QueueUserWorkItem(_ => Run(() =>
            {
                d(state);
                return true;
            }));
        }

        public T Run<T>(Func<T> work)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return work();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private sealed class ObservedScheduler(Action onQueue) : TaskScheduler
    {
        protected override void QueueTask(Task task)
        {
            onQueue();
            _ = ThreadPool.QueueUserWorkItem(_ => TryExecuteTask(task));
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks() => [];
    }
}
