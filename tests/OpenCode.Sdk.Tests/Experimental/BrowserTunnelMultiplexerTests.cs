using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Experimental.Support;
using OpenCode.Sdk.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Experimental;

public sealed class BrowserTunnelMultiplexerTests
{
    private const int Chunk = 16 * 1024;
    private const int Window = 512 * 1024;
    private const int CreditBatch = Window / 4;
    private const int Cancelled = 0;
    private const int PolicyDenied = 2;
    private const int ProtocolError = 4;

    private readonly ManualTimeProvider _time = new();

    [Test]
    public async Task A_Download_Should_Arrive_Whole_On_Batched_Credit_And_End_After_Both_Halves()
    {
        const int size = 3 * Window;
        var pool = new TrackingByteArrayPool();
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time, pool);
        var stream = await OpenAsync(tunnel, peer);
        var expected = Pattern(size);
        var serving = peer.ServeAsync(expected, Window);

        await stream.CompleteWritesAsync();
        var received = await ReadToEndAsync(stream);
        var credits = await serving.WaitAsync(HangGuard.Bound);

        await Assert.That(received).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(credits).All(static credit => credit >= CreditBatch);
        await Assert.That(await Start(() => stream.ReadAsync(new byte[1].AsMemory()))).IsEqualTo(0);

        // Both halves have ended, so the server hears of no reset before the next stream.
        await stream.DisposeAsync();
        var next = tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None);
        BrowserTunnelMessage message;
        do
        {
            message = await peer.NextAsync();
            await Assert.That(message.Type).IsNotEqualTo(BrowserTunnelMessage.Reset);
        } while (message.Type is not BrowserTunnelMessage.Open);

        await tunnel.DisposeAsync();
        await Assert.That(next.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    [Test]
    public async Task An_Upload_Should_Wait_For_Credit_And_End_Behind_Its_Last_Byte()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer, window: Chunk + 1);
        var expected = Pattern(2 * Chunk);

        var writing = Start(() => stream.WriteAsync(expected.AsMemory()));
        var first = await peer.NextAsync(BrowserTunnelMessage.Data);
        var second = await peer.NextAsync(BrowserTunnelMessage.Data);
        await Assert.That(first.Payload.Length).IsEqualTo(Chunk);
        await Assert.That(second.Payload.Length).IsEqualTo(1);
        await Assert.That(writing.IsCompleted).IsFalse();
        await Assert.That(Start(() => stream.WriteAsync(new byte[] { 1 }.AsMemory())).WaitAsync(HangGuard.Bound)).Throws<InvalidOperationException>();

        peer.Send(BrowserTunnelMessage.WindowUpdate, 1, Chunk);
        await writing.WaitAsync(HangGuard.Bound);
        await stream.CompleteWritesAsync().WaitAsync(HangGuard.Bound);
        var last = await peer.NextAsync(BrowserTunnelMessage.Data);
        _ = await peer.NextAsync(BrowserTunnelMessage.Finish);

        await Assert.That(first.Payload.Concat(second.Payload).Concat(last.Payload)).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(Start(() => stream.WriteAsync(new byte[] { 1 }.AsMemory())).WaitAsync(HangGuard.Bound)).Throws<InvalidOperationException>();
        await stream.CompleteWritesAsync().WaitAsync(HangGuard.Bound);
    }

    [Test]
    public async Task A_Small_Write_Should_Not_Wait_Behind_A_Large_One()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var bulk = await OpenAsync(tunnel, peer, window: 1024 * 1024);
        var small = await OpenAsync(tunnel, peer);
        peer.HoldSends();
        var writing = Start(() => bulk.WriteAsync(new byte[8 * Chunk].AsMemory()));
        _ = await peer.NextAsync(BrowserTunnelMessage.Data);

        await Assert.That(tunnel.Completion.IsCompleted).IsFalse();
        var answer = Start(() => small.WriteAsync(new byte[] { 1 }.AsMemory()));
        var opening = tunnel.OpenStreamAsync("localhost", 3, CancellationToken.None);
        peer.ReleaseSends();

        // Control frames pass everything; then the streams take turns.
        _ = await peer.AdmitAsync(Window);
        var turns = new List<uint> { (await peer.NextAsync()).StreamId, (await peer.NextAsync()).StreamId };
        await Assert.That(turns).IsEquivalentTo([1u, 2u], CollectionOrdering.Any);
        await Task.WhenAll(writing, answer, opening).WaitAsync(HangGuard.Bound);
        await (await opening).DisposeAsync();
    }

    [Test]
    public async Task A_Slow_Reader_Should_Hold_Up_No_Other_Stream_And_Keep_To_Its_Window()
    {
        var pool = new TrackingByteArrayPool();
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time, pool);
        var slow = await OpenAsync(tunnel, peer);
        var fast = await OpenAsync(tunnel, peer);
        for (var sent = 0; sent < Window; sent += Chunk)
        {
            peer.Send(BrowserTunnelMessage.Data, 1, new byte[Chunk]);
        }

        peer.Send(BrowserTunnelMessage.Data, 2, [1, 2, 3]);
        peer.Send(BrowserTunnelMessage.Finish, 2, []);
        await Assert.That(await ReadToEndAsync(fast)).IsEquivalentTo(new byte[] { 1, 2, 3 }, CollectionOrdering.Matching);

        peer.Send(BrowserTunnelMessage.Data, 1, [1]);
        var reset = await peer.NextAsync(BrowserTunnelMessage.Reset);
        await Assert.That(reset.StreamId).IsEqualTo(1u);
        await Assert.That(reset.Code).IsEqualTo(ProtocolError);
        await Assert.That(Start(() => slow.ReadAsync(new byte[1].AsMemory())).WaitAsync(HangGuard.Bound)).Throws<IOException>().WithMessageContaining("receive window", StringComparison.Ordinal);
        await tunnel.DisposeAsync();
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    [Test]
    public async Task All_Streams_Together_Should_Keep_To_The_Common_Limit()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        for (uint id = 1; id <= 17; id++)
        {
            _ = await OpenAsync(tunnel, peer);
            for (var sent = 0; sent < Window && (id < 17 || sent is 0); sent += 4 * Chunk)
            {
                peer.Send(BrowserTunnelMessage.Data, id, new byte[4 * Chunk]);
            }
        }

        var reset = await peer.NextAsync(BrowserTunnelMessage.Reset);
        await Assert.That(reset.StreamId).IsEqualTo(17u);
        await Assert.That(reset.Code).IsEqualTo(3);
    }

    [Test]
    [Arguments("dispose", Cancelled)]
    [Arguments("data after the end", ProtocolError)]
    [Arguments("too much credit", ProtocolError)]
    public async Task A_Stream_That_Ends_Early_Should_Be_Reset_At_The_Server(string cause, int code)
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer);
        switch (cause)
        {
            case "dispose":
                var reading = Start(() => stream.ReadAsync(new byte[1].AsMemory()));
                await stream.DisposeAsync();
                await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<ObjectDisposedException>();
                break;
            case "data after the end":
                peer.Send(BrowserTunnelMessage.Finish, 1, []);
                peer.Send(BrowserTunnelMessage.Data, 1, [1]);
                break;
            default:
                peer.Send(BrowserTunnelMessage.WindowUpdate, 1, 4 * 1024 * 1024);
                break;
        }

        var reset = await peer.NextAsync(BrowserTunnelMessage.Reset);
        await Assert.That(reset.Code).IsEqualTo(code);
    }

    [Test]
    public async Task A_Reset_By_The_Server_Should_Fail_The_Stream_With_Its_Reason()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer, window: 1);
        var reading = Start(() => stream.ReadAsync(new byte[1].AsMemory()));
        var writing = Start(() => stream.WriteAsync(new byte[2].AsMemory()));

        peer.Send(BrowserTunnelMessage.Reset, 1, 6, "connection lost");

        await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<IOException>().WithMessageContaining("connection lost", StringComparison.Ordinal);
        await Assert.That(writing.WaitAsync(HangGuard.Bound)).Throws<IOException>().WithMessageContaining("connection lost", StringComparison.Ordinal);
        await Assert.That(stream.CompleteWritesAsync().WaitAsync(HangGuard.Bound)).Throws<IOException>();
        await Assert.That(tunnel.Completion.IsCompleted).IsFalse();
    }

    [Test]
    public async Task OpenStreamAsync_Should_Fail_When_The_Server_Refuses_Or_The_Caller_Cancels()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var refused = tunnel.OpenStreamAsync("10.0.0.1", 80, CancellationToken.None);
        _ = await peer.NextAsync(BrowserTunnelMessage.Open);
        peer.Send(BrowserTunnelMessage.Reset, 1, PolicyDenied, string.Empty);
        await Assert.That(refused.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>().WithMessageContaining("egress policy", StringComparison.Ordinal);

        using var caller = new CancellationTokenSource();
        var canceled = tunnel.OpenStreamAsync("localhost", 80, caller.Token);
        _ = await peer.NextAsync(BrowserTunnelMessage.Open);
        await caller.CancelOnWorkerAsync();
        await Assert.That(canceled.WaitAsync(HangGuard.Bound)).Throws<OperationCanceledException>();
        await Assert.That((await peer.NextAsync(BrowserTunnelMessage.Reset)).Code).IsEqualTo(Cancelled);
    }

    [Test]
    [Arguments("", 80)]
    [Arguments("bad host", 80)]
    [Arguments("münchen.de", 80)]
    [Arguments("localhost", 0)]
    [Arguments("localhost", 65536)]
    public async Task OpenStreamAsync_Should_Keep_An_Address_From_The_Server_That_Would_End_The_Tunnel(string host, int port)
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);

        await Assert.That(tunnel.OpenStreamAsync(host, port, CancellationToken.None).WaitAsync(HangGuard.Bound)).Throws<ArgumentException>();

        _ = await OpenAsync(tunnel, peer);
    }

    [Test]
    [Arguments(32, false)]
    [Arguments(128, true)]
    public async Task OpenStreamAsync_Should_Refuse_More_Streams_Than_Upstream_Allows(int count, bool admit)
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        for (var index = 0; index < count; index++)
        {
            var open = tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None);
            if (admit)
            {
                _ = await peer.AdmitAsync(Window);
                _ = await open.WaitAsync(HangGuard.Bound);
            }
        }

        await Assert.That(tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None).WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>().WithMessageContaining("128", StringComparison.Ordinal);
    }

    [Test]
    public async Task A_Canceled_Write_Should_Give_The_Buffer_Back()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer, window: 1);
        using var caller = new CancellationTokenSource();
        var writing = Start(() => stream.WriteAsync(new byte[] { 1, 2 }.AsMemory(), caller.Token));
        _ = await peer.NextAsync(BrowserTunnelMessage.Data);
        await caller.CancelOnWorkerAsync();
        await Assert.That(writing.WaitAsync(HangGuard.Bound)).Throws<OperationCanceledException>();

        peer.Send(BrowserTunnelMessage.WindowUpdate, 1, 1);
        await Start(() => stream.WriteAsync(new byte[] { 3 }.AsMemory())).WaitAsync(HangGuard.Bound);
        await Assert.That((await peer.NextAsync(BrowserTunnelMessage.Data)).Payload).IsEquivalentTo(new byte[] { 3 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposeAsync_Should_End_Everything_That_Waits_And_Complete_Well()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer, window: 1);
        var ending = await OpenAsync(tunnel, peer);
        var reading = Start(() => stream.ReadAsync(new byte[1].AsMemory()));
        var writing = Start(() => stream.WriteAsync(new byte[2].AsMemory()));
        _ = await peer.NextAsync(BrowserTunnelMessage.Data);
        var opening = tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None);
        _ = await peer.NextAsync(BrowserTunnelMessage.Open);

        await tunnel.DisposeAsync().AsTask().WaitAsync(HangGuard.Bound);

        await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<IOException>();
        await Assert.That(writing.WaitAsync(HangGuard.Bound)).Throws<IOException>();
        await Assert.That(opening.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
        await Assert.That(ending.CompleteWritesAsync().WaitAsync(HangGuard.Bound)).Throws<IOException>();
        await tunnel.Completion.WaitAsync(HangGuard.Bound);
        await Assert.That((await peer.NextAsync(BrowserTunnelMessage.GoAway)).Code).IsEqualTo(Cancelled);
        await Assert.That(peer.IsClosed).IsTrue();
        await Assert.That(tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None).WaitAsync(HangGuard.Bound)).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task DisposeAsync_Should_Say_Goodbye_Behind_A_Send_That_Still_Runs()
    {
        using var peer = new BrowserTunnelPeer();
        var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer);
        peer.HoldSends();
        await Start(() => stream.WriteAsync(new byte[1].AsMemory()));
        _ = await peer.NextAsync(BrowserTunnelMessage.Data);

        var disposing = tunnel.DisposeAsync().AsTask();
        await Assert.That(disposing.WaitAsync(TimeSpan.FromMilliseconds(100))).Throws<TimeoutException>();
        peer.ReleaseSends();

        _ = await peer.NextAsync(BrowserTunnelMessage.GoAway);
        await disposing.WaitAsync(HangGuard.Bound);
    }

    [Test]
    public async Task DisposeAsync_Should_Wait_One_Second_For_A_Goodbye_Behind_A_Stuck_Send()
    {
        using var peer = new BrowserTunnelPeer();
        var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer);
        peer.HoldSends();
        await Start(() => stream.WriteAsync(new byte[1].AsMemory()));
        _ = await peer.NextAsync(BrowserTunnelMessage.Data);

        var disposing = tunnel.DisposeAsync().AsTask();
        await _time.WaitForArmedAsync(TimeSpan.FromSeconds(1), HangGuard.Bound);
        _time.Advance(TimeSpan.FromSeconds(1));
        await _time.WaitForArmedAsync(TimeSpan.FromSeconds(5), HangGuard.Bound);
        _time.Advance(TimeSpan.FromSeconds(5));

        await disposing.WaitAsync(HangGuard.Bound);
        await Assert.That(peer.IsClosed).IsFalse();
        await Assert.That(peer.IsDisposed).IsTrue();
    }

    [Test]
    [Arguments("goaway", "replaced")]
    [Arguments("goaway without a reason", "closed by server")]
    [Arguments("close", "code 4002 (replaced)")]
    [Arguments("broken frame", "protocol")]
    [Arguments("silence", "heartbeat")]
    public async Task Completion_Should_Fail_With_The_Reason_When_The_Application_Did_Not_End_The_Tunnel(string cause, string reason)
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);
        var stream = await OpenAsync(tunnel, peer);
        var reading = Start(() => stream.ReadAsync(new byte[1].AsMemory()));
        switch (cause)
        {
            case "goaway":
                peer.Send(BrowserTunnelMessage.GoAway, 0, 5, "replaced");
                break;
            case "goaway without a reason":
                peer.Send(BrowserTunnelMessage.GoAway, 0, 0, string.Empty);
                break;
            case "close":
                peer.Close(4002, "replaced");
                break;
            case "broken frame":
                peer.Send([1, 2, 3]);
                await Assert.That((await peer.NextAsync(BrowserTunnelMessage.GoAway)).Code).IsEqualTo(ProtocolError);
                break;
            default:
                await StaySilentAsync(peer);
                break;
        }

        await Assert.That(tunnel.Completion.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>().WithMessageContaining(reason, StringComparison.Ordinal);
        await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<IOException>().WithMessageContaining(reason, StringComparison.Ordinal);
        await Assert.That(tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None).WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>().WithMessageContaining(reason, StringComparison.Ordinal);
        await tunnel.DisposeAsync().AsTask().WaitAsync(HangGuard.Bound);
        await Assert.That(peer.IsDisposed).IsTrue();
    }

    [Test]
    public async Task A_Ping_Should_Be_Answered_With_Its_Token()
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelMultiplexer(peer, _time);

        peer.Send(BrowserTunnelMessage.Ping, 0, [1, 2, 3, 4, 5, 6, 7, 8]);

        await Assert.That((await peer.NextAsync(BrowserTunnelMessage.Pong)).Payload)
            .IsEquivalentTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, CollectionOrdering.Matching);
    }

    private static async Task<BrowserTunnelStream> OpenAsync(BrowserTunnelMultiplexer tunnel, BrowserTunnelPeer peer, int window = Window)
    {
        var opening = tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None);
        _ = await peer.AdmitAsync(window);
        return await opening.WaitAsync(HangGuard.Bound);
    }

    /// <summary>Pings go out at 25, 50 and 75 seconds only while the server was heard in the last 60.</summary>
    private async Task StaySilentAsync(BrowserTunnelPeer peer)
    {
        var interval = TimeSpan.FromSeconds(25);
        _time.Advance(interval);
        _ = await peer.NextAsync(BrowserTunnelMessage.Ping);
        _time.Advance(interval);
        _ = await peer.NextAsync(BrowserTunnelMessage.Ping);
        _time.Advance(interval);
    }

    private static async Task<byte[]> ReadToEndAsync(BrowserTunnelStream stream)
    {
        using var received = new MemoryStream();
        await stream.CopyToAsync(received).WaitAsync(HangGuard.Bound);
        return received.ToArray();
    }

    /// <summary>Starts a read or a write that a test observes later, as a task it may ask more than once.</summary>
    private static async Task<int> Start(Func<ValueTask<int>> operation) => await operation();

    private static async Task Start(Func<ValueTask> operation) => await operation();

    private static byte[] Pattern(int length) => [.. Enumerable.Range(0, length).Select(static index => (byte)(index * 31))];
}
