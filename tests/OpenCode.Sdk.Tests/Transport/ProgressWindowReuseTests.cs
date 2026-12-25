using System.Net;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;
using OpenCode.Sdk.Tests.Transport.Support;

namespace OpenCode.Sdk.Tests.Transport;

/// <summary>
/// One call after another can run under the same progress window. Nothing of a finished call may then
/// reach the next one: not its caller's token, and not its deadline. The handler sees the very token of
/// the window, so equal tokens mean the same window.
/// </summary>
public sealed class ProgressWindowReuseTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    [Test]
    public async Task A_Finished_Call_Should_Not_Cancel_The_Next()
    {
        using var scenario = new Scenario();
        using var finished = new CancellationTokenSource();
        _ = await scenario.CallAsync(finished.Token);

        // Longer than the window: a deadline that the finished call left behind would pass while nothing runs.
        scenario.Time.Advance(Window + Window);

        var next = scenario.HoldCallAsync();
        await finished.CancelOnWorkerAsync();
        scenario.Time.Advance(Window - TimeSpan.FromTicks(1));
        await Assert.That(scenario.Tokens[1].IsCancellationRequested).IsFalse();
        scenario.Time.Advance(TimeSpan.FromTicks(1));

        await Assert.That(next.WaitAsync(HangGuard.Bound)).Throws<OpenCodeTransportException>();
        await Assert.That((await scenario.CallAsync()).Status).IsEqualTo(200);
#if NET
        await Assert.That(scenario.Tokens[1]).IsEqualTo(scenario.Tokens[0]);
#endif
        await Assert.That(scenario.Tokens[2]).IsNotEqualTo(scenario.Tokens[1]).Because("a window that was cut is of no more use");
    }

    [Test]
    public async Task A_Reused_Window_Should_Still_Tell_The_Caller_From_A_Disposed_Client()
    {
        using var scenario = new Scenario();
        using var caller = new CancellationTokenSource();
        _ = await scenario.CallAsync();
        var canceled = scenario.HoldCallAsync(caller.Token);
        await caller.CancelOnWorkerAsync();
        var failure = await Assert.That(canceled.WaitAsync(HangGuard.Bound)).Throws<OperationCanceledException>();
        await Assert.That(failure!.CancellationToken).IsEqualTo(caller.Token);

        _ = await scenario.CallAsync();
        var orphaned = scenario.HoldCallAsync();
        scenario.DisposeClient();
        await Assert.That(orphaned.WaitAsync(HangGuard.Bound)).Throws<ObjectDisposedException>();
#if NET
        await Assert.That(scenario.Tokens[1]).IsEqualTo(scenario.Tokens[0]);
        await Assert.That(scenario.Tokens[3]).IsEqualTo(scenario.Tokens[2]);
#endif
    }

    [Test]
    public async Task Calls_At_The_Same_Time_Should_Not_Share_A_Window()
    {
        using var scenario = new Scenario();
        _ = await scenario.CallAsync();
        var held = scenario.HoldCallAsync();
        _ = await scenario.CallAsync();
        await Assert.That(scenario.Tokens[2]).IsNotEqualTo(scenario.Tokens[1]);

        scenario.Release();
        await Assert.That((await held.WaitAsync(HangGuard.Bound)).Status).IsEqualTo(200);
    }

    /// <summary>A caller's handler may keep the token, and a caller's request body may restart the window late.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Window_That_Someone_Else_May_Still_Hold_Should_Not_Be_Reused(bool callersHandler)
    {
        using var scenario = new Scenario(callersHandler);
        using var body = new MemoryStream([1]);
        _ = await (callersHandler ? scenario.CallAsync() : scenario.UploadAsync(body));
        _ = await scenario.CallAsync();

        await Assert.That(scenario.Tokens[1]).IsNotEqualTo(scenario.Tokens[0]);
    }

#if NET
    [Test]
    public async Task A_Handler_Behind_An_HttpClient_Should_Not_Get_The_Token_Of_A_Reused_Window()
    {
        using var scenario = new Scenario(throughHttpClient: true);
        using var caller = new CancellationTokenSource();
        _ = await scenario.CallAsync();
        _ = await scenario.CallAsync();
        await Assert.That(scenario.ReadTokens[^1]).IsEqualTo(scenario.ReadTokens[0]).Because("both calls ran under one window");

        var next = scenario.HoldCallAsync(caller.Token);
        await caller.CancelOnWorkerAsync();
        await Assert.That(next.WaitAsync(HangGuard.Bound)).Throws<OperationCanceledException>();

        await Assert.That(scenario.ReadTokens[0].IsCancellationRequested).IsTrue().Because("the third call ran under it too");
        await Assert.That(scenario.Tokens[2].IsCancellationRequested).IsTrue();
        await Assert.That(scenario.Tokens[0].IsCancellationRequested).IsFalse().Because("a handler may keep what it got");
        await Assert.That(scenario.Tokens).DoesNotContain(scenario.ReadTokens[0]);
    }
#endif

    private sealed class Scenario : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _transport;
        private readonly Pipeline _pipeline;
        private readonly SemaphoreSlim _released = new(0);
        private bool _holds;

        public Scenario(bool callersHandler = false, bool throughHttpClient = false)
        {
            _transport = throughHttpClient ? new HttpClient(this, disposeHandler: false) : new HttpMessageInvoker(this, disposeHandler: false);
            _pipeline = new Pipeline(_transport, ownsHttpClient: false,
                new OpenCodeClientOptions { Endpoint = PipelineFactory.Endpoint, NetworkTimeout = Window },
                time: Time, httpHandler: callersHandler ? this : null);
        }

        public ManualTimeProvider Time { get; } = new();

        public List<CancellationToken> Tokens { get; } = [];

        /// <summary>Gets the tokens that the answers' streams were read under.</summary>
        public List<CancellationToken> ReadTokens { get; } = [];

        public Task<TestResponse> CallAsync(CancellationToken cancellationToken = default) =>
            _pipeline.ExecuteAsync("test.operation", HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, cancellationToken);

        public Task<TestResponse> UploadAsync(Stream body) =>
            _pipeline.ExecuteAsync("test.operation", HttpMethod.Post, "/api/info", body, new RecordingResponseAdapter(), options: null, CancellationToken.None);

        public Task<TestResponse> HoldCallAsync(CancellationToken cancellationToken = default)
        {
            _holds = true;
            return CallAsync(cancellationToken);
        }

        public void DisposeClient() => _pipeline.Dispose();

        public void Release() => _ = _released.Release();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Tokens.Add(cancellationToken);
            if (_holds)
            {
                _holds = false;
                await _released.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ObservedStream(ReadTokens)) };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pipeline.Dispose();
                _transport.Dispose();
                _released.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class ObservedStream(List<CancellationToken> tokens) : MemoryStream("{}"u8.ToArray())
    {
#if NET
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            tokens.Add(cancellationToken);
            return base.ReadAsync(buffer, cancellationToken);
        }
#else
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            tokens.Add(cancellationToken);
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }
#endif
    }
}
