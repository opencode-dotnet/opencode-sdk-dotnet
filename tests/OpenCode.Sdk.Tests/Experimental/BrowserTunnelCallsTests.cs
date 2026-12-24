using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental;

/// <summary>The older way: a server that refuses the ticket, and then one RPC call for each step of a stream.</summary>
public sealed class BrowserTunnelCallsTests : IDisposable
{
    private const string Ids = "\"sessionID\":\"ses_1\",\"connectionID\":\"browser-1\"";

    private readonly Plugin _plugin = new();
    private readonly ManualTimeProvider _time = new();
    private readonly Pipeline _pipeline;

    public BrowserTunnelCallsTests()
    {
        _pipeline = Pipeline.Create(new OpenCodeClientOptions { Endpoint = new Uri("http://localhost:1"), HttpHandler = _plugin }, _time);
    }

    [Test]
    public async Task A_Stream_Should_Carry_Bytes_And_Both_Ends_By_Calls()
    {
        await using var tunnel = await ConnectAsync();
        var opening = tunnel.OpenStreamAsync("localhost", 3000);
        var open = await _plugin.NextAsync("open");
        await Assert.That(open.Input).IsEqualTo("{" + Ids + ",\"target\":{\"host\":\"localhost\",\"port\":3000}}");
        open.Answer("\"t1\"");
        var stream = new Caller(await opening);

        var sent = new byte[(64 * 1024) + 1];
        sent[^1] = 7;
        var writing = stream.WriteAsync(sent);
        var write = await _plugin.NextAsync("write");
        await Assert.That(write.Input).Contains("\"data\":\"" + Convert.ToBase64String(new byte[64 * 1024]) + "\",\"end\":false");
        await Assert.That(stream.CompleteWritesAsync()).Throws<InvalidOperationException>();
        write.Answer("null");
        write = await _plugin.NextAsync("write");
        await Assert.That(write.Input).IsEqualTo("{" + Ids + ",\"tunnelID\":\"t1\",\"data\":\"Bw==\",\"end\":false}");
        write.Answer("null");
        await writing;
        var completing = stream.CompleteWritesAsync();
        write = await _plugin.NextAsync("write");
        await Assert.That(write.Input).IsEqualTo("{" + Ids + ",\"tunnelID\":\"t1\",\"data\":\"\",\"end\":true}");
        write.Answer("null");
        await completing;

        var reading = stream.ReadAsync(2);
        var read = await _plugin.NextAsync("read");
        await Assert.That(read.Input).IsEqualTo("{" + Ids + ",\"tunnelID\":\"t1\"}");
        var second = stream.ReadAsync(1);
        read.Answer("""{"data":"AQID","eof":false}""");
        await Assert.That(second).Throws<InvalidOperationException>();
        await Assert.That(await reading).IsEqualTo("01-02");
        await Assert.That(await stream.ReadAsync(2)).IsEqualTo("03");
        reading = stream.ReadAsync(2);
        read = await _plugin.NextAsync("read");
        _plugin.Automatic.Add("read", static call => call.Refuse("a call after the end"));
        read.Answer("""{"data":"","eof":true}""");
        await Assert.That(await reading).IsEmpty();
        await Assert.That(await stream.ReadAsync(2)).IsEmpty();
        await Assert.That((await _plugin.NextAsync("close")).Input).IsEqualTo("{" + Ids + ",\"tunnelID\":\"none\"}");

        stream.Close();
        await Assert.That((await _plugin.NextAsync("close")).Input).IsEqualTo("{" + Ids + ",\"tunnelID\":\"t1\"}");
        await Assert.That(stream.ReadAsync(1)).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task An_End_Should_Not_Look_Complete_When_The_Browser_Is_No_Longer_Attached()
    {
        await using var tunnel = await ConnectAsync();
        var stream = await OpenAsync(tunnel);
        const string reason = "Browser attachment is unavailable; its network connections were closed.";
        _plugin.Automatic["close"] = static call => call.Refuse(reason);
        var reading = stream.ReadAsync(1);

        (await _plugin.NextAsync("read")).Answer("""{"data":"","eof":true}""");

        await Assert.That(reading).Throws<IOException>().WithMessage(reason, StringComparison.Ordinal);
        await Assert.That(stream.ReadAsync(1)).Throws<IOException>().WithMessage(reason, StringComparison.Ordinal);
    }

    [Test]
    public async Task A_Canceled_Read_Should_Leave_Its_Bytes_To_The_Next_Read()
    {
        await using var tunnel = await ConnectAsync();
        var stream = await OpenAsync(tunnel);
        using var caller = new CancellationTokenSource();
        var canceled = stream.ReadAsync(1, caller.Token);
        var read = await _plugin.NextAsync("read");

        await caller.CancelOnWorkerAsync();
        var failure = await Assert.That(canceled).Throws<OperationCanceledException>();
        await Assert.That(failure!.CancellationToken).IsEqualTo(caller.Token);
        await Assert.That(read.Ended.IsCancellationRequested).IsFalse();
        await Assert.That(stream.CompleteWritesAsync(caller.Token)).Throws<OperationCanceledException>();

        _plugin.Automatic.Add("read", static call => call.Refuse("a second call"));
        read.Answer("""{"data":"BQ==","eof":false}""");
        await Assert.That(await stream.ReadAsync(1)).IsEqualTo("05");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Canceled_Write_Should_End_The_Stream_With_A_Reason(bool complete)
    {
        var tunnel = await ConnectAsync();
        var stream = await OpenAsync(tunnel);
        using var caller = new CancellationTokenSource();
        using var reader = new CancellationTokenSource();
        var reading = stream.ReadAsync(1, reader.Token);
        var writing = complete ? stream.CompleteWritesAsync(caller.Token) : stream.WriteAsync(cancellationToken: caller.Token);
        var write = await _plugin.NextAsync("write");
        write.StaysWhenCanceled = true;

        await caller.CancelOnWorkerAsync();

        // The server destroys the connection and reports a clean end to the reader, here before the write is back.
        (await _plugin.NextAsync("read")).Answer("""{"data":"","eof":true}""");
        await Assert.That(reading.WaitAsync(TimeSpan.FromMilliseconds(100))).Throws<TimeoutException>();
        _plugin.Automatic.Add("read", static call => call.Refuse("a second call"));
        await reader.CancelOnWorkerAsync();
        await Assert.That(reading).Throws<OperationCanceledException>();
        reading = stream.ReadAsync(1);
        write.Answer("null");
        var failure = await Assert.That(writing).Throws<OperationCanceledException>();
        await Assert.That(failure!.CancellationToken).IsEqualTo(caller.Token);
        _plugin.Automatic.Add("write", static call => call.Answer("null"));
        await Assert.That(stream.WriteAsync()).Throws<IOException>();
        await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<IOException>().WithMessageContaining("not answered", StringComparison.Ordinal);
        _ = await _plugin.NextAsync("close");
    }

    [Test]
    public async Task A_Refused_Call_Should_Fail_With_The_Servers_Reason()
    {
        await using var tunnel = await ConnectAsync();
        var opening = tunnel.OpenStreamAsync("localhost", 80);
        (await _plugin.NextAsync("open")).Refuse("Browser attachment has reached its 64-connection limit.");
        await Assert.That(opening).Throws<OpenCodeTransportException>().WithMessageContaining("64-connection limit", StringComparison.Ordinal);

        var stream = await OpenAsync(tunnel);
        var writing = stream.WriteAsync();
        (await _plugin.NextAsync("write")).Refuse("write EPIPE");
        await Assert.That(writing).Throws<IOException>().WithMessage("write EPIPE", StringComparison.Ordinal);

        // The caller cancels while its read already fails: the failure is the stream's, never the SDK's own exception.
        using var caller = TimedCancellation.Create(TimeSpan.FromSeconds(1), _time);
        _plugin.Automatic.Add("read", call =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            call.Refuse("read ECONNRESET");
        });
        await Assert.That(stream.ReadAsync(1, caller.Token)).Throws<IOException>().WithMessage("read ECONNRESET", StringComparison.Ordinal);
        await Assert.That(stream.ReadAsync(1)).Throws<IOException>().WithMessage("read ECONNRESET", StringComparison.Ordinal);
    }

    [Test]
    public async Task A_Write_Without_An_Answer_Should_End_The_Stream_And_A_Read_Should_Wait()
    {
        _plugin.Automatic.Clear();
        var tunnel = await ConnectAsync();
        var stream = await OpenAsync(tunnel);
        var reading = stream.ReadAsync(1);
        var read = await _plugin.NextAsync("read");
        _time.Advance(TimeSpan.FromHours(1));
        await Assert.That(read.Ended.IsCancellationRequested).IsFalse();

        var writing = stream.WriteAsync();
        var write = await _plugin.NextAsync("write");
        _time.Advance(TimeSpan.FromSeconds(30));
        await Assert.That(write.Ended.IsCancellationRequested).IsTrue();
        await Assert.That(writing.WaitAsync(HangGuard.Bound)).Throws<IOException>();
        await Assert.That(reading.WaitAsync(HangGuard.Bound)).Throws<IOException>();

        // Disposal waits for the closing call, and no longer than upstream does.
        var close = await _plugin.NextAsync("close");
        var disposing = tunnel.DisposeAsync().AsTask();
        await Assert.That(disposing.IsCompleted).IsFalse();
        _time.Advance(TimeSpan.FromSeconds(5));
        await Assert.That(close.Ended.IsCancellationRequested).IsTrue();
        await disposing.WaitAsync(HangGuard.Bound);
    }

    [Test]
    [Arguments("read")]
    [Arguments("write")]
    public async Task Disposal_Should_End_Every_Stream_And_One_That_Still_Opens(string running)
    {
        _plugin.Automatic.Clear();
        var tunnel = await ConnectAsync();
        var stream = await OpenAsync(tunnel);
        using var caller = new CancellationTokenSource();
        var leftBehind = running is "read" ? stream.ReadAsync(1, caller.Token) : stream.WriteAsync(cancellationToken: caller.Token);
        var call = await _plugin.NextAsync(running);
        call.StaysWhenCanceled = true;
        await caller.CancelOnWorkerAsync();
        var opening = tunnel.OpenStreamAsync("localhost", 80);
        var open = await _plugin.NextAsync("open");

        var disposing = tunnel.DisposeAsync().AsTask();
        var close = await _plugin.NextAsync("close");
        await Assert.That(call.Ended.IsCancellationRequested).IsTrue();
        await Assert.That(tunnel.Completion.IsCompleted).IsFalse();
        close.Answer("null");
        await Assert.That(disposing.WaitAsync(TimeSpan.FromMilliseconds(100))).Throws<TimeoutException>();
        call.Answer("null");
        await disposing.WaitAsync(HangGuard.Bound);
        await tunnel.Completion;
        await Assert.That(leftBehind).Throws<OperationCanceledException>();
        await Assert.That(stream.ReadAsync(1)).Throws<IOException>();

        var closed = string.Empty;
        _plugin.Automatic.Add("close", call =>
        {
            closed = call.Input;
            call.Answer("null");
        });
        open.Answer("\"t2\"");
        await Assert.That(opening.WaitAsync(HangGuard.Bound)).Throws<ObjectDisposedException>();
        await Assert.That(closed).Contains("\"t2\"");
        await Assert.That(tunnel.OpenStreamAsync("localhost", 80)).Throws<ObjectDisposedException>();
    }

    public void Dispose()
    {
        _pipeline.Dispose();
        _plugin.Dispose();
    }

    private async Task<BrowserTunnelConnection> ConnectAsync()
    {
        var connecting = new BrowserTunnelConnector(_pipeline, new BrowserTunnelOptions
        {
            SessionId = "ses_1",
            ConnectionId = "browser-1",
            WebSocketFactory = () => throw new InvalidOperationException("The calls need no socket."),
        }).ConnectAsync(CancellationToken.None);
        (await _plugin.NextAsync("ticket")).Refuse("Browser stream tunnel is disabled.");
        return await connecting.WaitAsync(HangGuard.Bound);
    }

    private async Task<Caller> OpenAsync(BrowserTunnelConnection tunnel)
    {
        var opening = tunnel.OpenStreamAsync("localhost", 80);
        (await _plugin.NextAsync("open")).Answer("\"t1\"");
        return new Caller(await opening.WaitAsync(HangGuard.Bound));
    }

    private sealed class Caller(BrowserTunnelStream stream)
    {
        public void Close() => stream.Close();

        public Task CompleteWritesAsync(CancellationToken cancellationToken = default) => stream.CompleteWritesAsync(cancellationToken);

        public async Task<string> ReadAsync(int size, CancellationToken cancellationToken = default)
        {
            var buffer = new byte[size];
            return BitConverter.ToString(buffer, 0, await stream.ReadAsync(buffer.AsMemory(), cancellationToken));
        }

        public async Task WriteAsync(byte[]? data = null, CancellationToken cancellationToken = default) =>
            await stream.WriteAsync((data ?? new byte[1]).AsMemory(), cancellationToken);
    }

    private sealed class Call(string input, CancellationToken ended)
    {
        private readonly Channel<(HttpStatusCode Status, string Body)> _answer = Channel.CreateUnbounded<(HttpStatusCode, string)>();

        public string Input => input;

        public CancellationToken Ended => ended;

        public bool StaysWhenCanceled { get; set; }

        public void Answer(string output) => _answer.Writer.TryWrite((HttpStatusCode.OK, "{\"output\":" + output + "}"));

        public void Refuse(string message) => _answer.Writer.TryWrite((HttpStatusCode.BadRequest,
            "{\"_tag\":\"RpcError\",\"type\":\"unavailable\",\"message\":\"" + message + "\",\"data\":{}}"));

        public async Task<HttpResponseMessage> AnsweredAsync()
        {
            try
            {
                var (status, body) = await _answer.Reader.ReadAsync(ended);
                return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
            catch (OperationCanceledException) when (StaysWhenCanceled)
            {
                _ = await _answer.Reader.ReadAsync(CancellationToken.None);
                throw;
            }
        }
    }

    /// <summary>The browser plugin. The test answers each call that has no automatic answer.</summary>
    private sealed class Plugin : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, Channel<Call>> _calls = new(StringComparer.Ordinal);

        public Dictionary<string, Action<Call>> Automatic { get; } = new(StringComparer.Ordinal) { ["close"] = static call => call.Answer("null") };

        public async Task<Call> NextAsync(string method) => await Calls(method).Reader.ReadAsync().AsTask().WaitAsync(HangGuard.Bound);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var method = request.RequestUri!.AbsolutePath.Split('.')[^1];
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            var call = new Call(body.RootElement.GetProperty("input").GetRawText(), cancellationToken);
            _ = Calls(method).Writer.TryWrite(call);
            if (Automatic.TryGetValue(method, out var answer))
            {
                answer(call);
            }

            return await call.AnsweredAsync();
        }

        private Channel<Call> Calls(string method) => _calls.GetOrAdd(method, static _ => Channel.CreateUnbounded<Call>());
    }
}
