using System.Net;
using System.Net.Http.Headers;
using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// One subscription that opens the connection, reads its first event and leaves while the next read waits for the
/// server, as an application does. The other subscription rows leave after the server ended the stream, where no
/// read is left to cancel, so they do not show what leaving costs.
/// </summary>
/// <remarks>
/// The connection closes in the background. The row waits for its end, because a next one that opened earlier would
/// find the read buffers still in use and count new ones. Only the feed below the client can be waited for.
/// </remarks>
[MemoryDiagnoser]
public class SubscriptionLifetimeBenchmarks : IDisposable
{
    private static readonly OpenCodeClientOptions Options = new()
    {
        Endpoint = new Uri("https://benchmark.invalid"),
        Password = "benchmark",
    };

    private readonly SemaphoreSlim _reading = new(initialCount: 0);
    private OpenConnectionHandler? _handler;
    private HttpClient? _httpClient;
    private Pipeline? _pipeline;
    private SharedEventFeed? _feed;

    /// <summary>Proves that the subscription reads the connection's first event and leaves with a read pending.</summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        _handler = new OpenConnectionHandler(BenchmarkFixtures.EventStream([BenchmarkFixtures.ConnectedEventBody()]), () => _reading.Release());
        _httpClient = new HttpClient(_handler);
        _pipeline = new Pipeline(_httpClient, ownsHttpClient: false, Options);
        _feed = new SharedEventFeed(_pipeline);
        if (await LeaveWhileConnectedAsync().ConfigureAwait(false) is not EventServerConnected || _handler.LastBody!.PendingReads != 1)
        {
            throw new InvalidOperationException("The subscription did not leave while its connection waited for the server.");
        }
    }

    [Benchmark]
    public async Task<IEvent?> LeaveWhileConnectedAsync()
    {
        IEvent? opened;
        var events = _feed!.Subscribe(EventSelection.Capture(null), CancellationToken.None).GetAsyncEnumerator();
        await using (events.ConfigureAwait(false))
        {
            _ = await events.MoveNextAsync().ConfigureAwait(false);
            await _reading.WaitAsync().ConfigureAwait(false);
            opened = events.Current;
        }

        await _feed.JoinAsync().ConfigureAwait(false);
        return opened;
    }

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
            _feed?.Dispose();
            _pipeline?.Dispose();
            _httpClient?.Dispose();
            _handler?.Dispose();
            _reading.Dispose();
        }
    }

    /// <summary>Answers each request with a connection that opens and then stays silent.</summary>
    private sealed class OpenConnectionHandler(byte[] opening, Action onPending) : HttpMessageHandler
    {
        public PendingReadStream? LastBody { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = new OpenConnectionStream(opening, onPending);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(LastBody) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(response);
        }
    }

    /// <summary>Serves the opening to the first read; the next one stays pending until it is cancelled.</summary>
    private sealed class OpenConnectionStream(byte[] opening, Action onPending) : PendingReadStream
    {
        private bool _opened;

#if NET
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = _opened ? base.ReadAsync(buffer, cancellationToken) : new ValueTask<int>(Open(buffer.Span));
#else
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = _opened ? base.ReadAsync(buffer, offset, count, cancellationToken) : Task.FromResult(Open(buffer.AsSpan(offset, count)));
#endif
            if (PendingReads > 0)
            {
                onPending();
            }

            return read;
        }

        private int Open(Span<byte> buffer)
        {
            _opened = true;
            opening.CopyTo(buffer);
            return opening.Length;
        }
    }
}
