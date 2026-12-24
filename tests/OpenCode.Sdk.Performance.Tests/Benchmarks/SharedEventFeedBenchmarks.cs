using System.Text;
using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// One connection's events delivered to the subscribers of one client, which all share that
/// connection: to one subscriber, to eight, and to one that asks for a single event type.
/// </summary>
/// <remarks>
/// <para>One more subscriber: subtract <see cref="OneSubscriberAsync"/> from
/// <see cref="EightSubscribersAsync"/> and divide by 7. An event the subscriber did not ask for:
/// subtract <see cref="OneTypeSubscriberAsync"/> on <c>idle-x64</c> from the same row on
/// <c>mixed-x1024</c> and divide by 960. Both deliver the same 64 idle events, and the mixed
/// connection carries 960 text deltas beside them.</para>
/// <para>The figures per item count the connection's events, not the deliveries. The whole
/// connection fits a subscriber's queue of 4,096 waiting events, so no row can overflow.</para>
/// </remarks>
[MemoryDiagnoser]
public class SharedEventFeedBenchmarks : IDisposable
{
    private const int IdleEvents = 64;
    private const int DeltasPerIdle = 15;
    private const int ManySubscribers = 8;

    private static readonly OpenCodeClientOptions Options = new()
    {
        Endpoint = new Uri("https://benchmark.invalid"),
        Password = "benchmark",
    };

    private static readonly EventSubscribeRequest IdleOnly = new() { Types = [EventType.SessionIdle] };

    private readonly SemaphoreSlim _release = new(initialCount: 0);
    private CannedResponseHandler? _canned;
    private HeldResponseHandler? _handler;
    private HttpClient? _httpClient;
    private OpenCodeClient? _client;

    public static IEnumerable<WireFixture> Fixtures()
    {
        yield return Connection("idle-x64", deltasPerIdle: 0);
        yield return Connection("mixed-x1024", DeltasPerIdle);
    }

    [ParamsSource(nameof(Fixtures))]
    public WireFixture Fixture { get; set; } = null!;

    /// <summary>
    /// Proves that each subscriber gets every event it asked for and no other, and that eight
    /// subscribers open one connection.
    /// </summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        _canned = new CannedResponseHandler(Fixture.Bytes, "text/event-stream");
        _handler = new HeldResponseHandler(_canned, _release);
        _httpClient = new HttpClient(_handler);
        _client = new OpenCodeClient(_httpClient, Options);

        await RequireEventsAsync(request: null, deltas: Fixture.Items - IdleEvents).ConfigureAwait(false);
        await RequireEventsAsync(IdleOnly, deltas: 0).ConfigureAwait(false);

        var requests = _handler.Requests;
        var delivered = await OldEightSubscribersAsync().ConfigureAwait(false);
        if (delivered != ManySubscribers * (Fixture.Items + 1) || _handler.Requests != requests + 1)
        {
            throw new InvalidOperationException("The eight subscribers did not each read the whole of one shared connection.");
        }
    }

    /// <summary>Every event of the connection to one subscriber.</summary>
    [Benchmark]
    public Task<int> OneSubscriberAsync() => ReadConnectionAsync(subscribers: 1, request: null, Fixture.Items + 1);

    /// <summary>Every event of the same connection to each of eight subscribers.</summary>
        [Benchmark]
    public int EightSubscribersAsync() => StringProbe.Run(2);

    private Task<int> OldEightSubscribersAsync() => ReadConnectionAsync(ManySubscribers, request: null, Fixture.Items + 1);

    /// <summary>The connection's idle events alone to one subscriber that asks for that type.</summary>
        [Benchmark]
    public int OneTypeSubscriberAsync() => StringProbe.Run(3);

    private Task<int> OldOneTypeSubscriberAsync() => ReadConnectionAsync(subscribers: 1, IdleOnly, IdleEvents + 1);

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client?.Dispose();
            _release.Dispose();
            _httpClient?.Dispose();
            _handler?.Dispose();
            _canned?.Dispose();
        }
    }

    /// <summary>
    /// A connection that opens with <c>server.connected</c> and ends with an idle event, so the
    /// subscriber that asks for idle events leaves only after the connection's last event.
    /// </summary>
    private static WireFixture Connection(string name, int deltasPerIdle)
    {
        var delta = Encoding.UTF8.GetBytes(BenchmarkFixtures.PromptTextDeltaBody("evt_delta"));
        var events = Enumerable.Range(0, IdleEvents)
            .SelectMany(_ => Enumerable.Repeat(delta, deltasPerIdle).Append(BenchmarkFixtures.SessionIdleEventBody()))
            .ToArray();
        return new WireFixture(name, BenchmarkFixtures.EventStream([BenchmarkFixtures.ConnectedEventBody(), .. events]), events.Length,
            payloadBytesPerItem: (int)events.Average(static body => body.Length));
    }

    /// <summary>
    /// Admits every subscriber, lets the connection answer, and reads it to its last event. A
    /// subscriber is admitted before its first wait, so none of them misses an event.
    /// </summary>
    private async Task<int> ReadConnectionAsync(int subscribers, EventSubscribeRequest? request, int events)
    {
        var readers = new Task<int>[subscribers];
        for (var index = 0; index < readers.Length; index++)
        {
            readers[index] = ReadSubscriptionAsync(request, events);
        }

        _ = _release.Release();
        var counts = await Task.WhenAll(readers).ConfigureAwait(false);
        return counts.Sum();
    }

    private async Task<int> ReadSubscriptionAsync(EventSubscribeRequest? request, int events, List<IEvent>? seen = null)
    {
        var count = 0;
        await foreach (var item in _client!.Events.SubscribeAsync(request).ConfigureAwait(false))
        {
            seen?.Add(item);
            if (++count == events)
            {
                break;
            }
        }

        return count;
    }

    private async Task RequireEventsAsync(EventSubscribeRequest? request, int deltas)
    {
        var seen = new List<IEvent>();
        _ = _release.Release();
        _ = await ReadSubscriptionAsync(request, 1 + deltas + IdleEvents, seen).ConfigureAwait(false);
        if (seen[0] is not EventServerConnected || seen.OfType<SessionTextDelta>().Count() != deltas
            || seen.OfType<SessionIdle>().Count() != IdleEvents)
        {
            throw new InvalidOperationException("The subscriber did not get exactly the events it asked for.");
        }
    }

    /// <summary>Holds each response until it is released, so every subscriber is in place before the first event.</summary>
    private sealed class HeldResponseHandler(HttpMessageHandler inner, SemaphoreSlim release) : DelegatingHandler(inner)
    {
        /// <summary>Gets how many connections the client opened.</summary>
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            await release.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
