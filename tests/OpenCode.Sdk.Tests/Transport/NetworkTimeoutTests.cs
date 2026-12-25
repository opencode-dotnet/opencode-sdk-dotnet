using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Support;
using OpenCode.Sdk.Tests.Transport.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Transport;

/// <summary>
/// The network timeout as a caller sets it: the client's value bounds an ordinary call, a
/// per-call value wins either way, and a long-poll operation runs with no window unless the call
/// sets one, because its server answers only when the work ends. The server here holds its
/// answer, so the window alone decides when the exchange is cut; the clock is the test's, and each
/// check reads the token the exchange was sent under, which the window cancels the moment it passes.
/// </summary>
public sealed class NetworkTimeoutTests
{
    private const string OrdinaryOperation = "test.operation";

    private const string LongPollOperation = "session.shell";

    private const string RpcOperation = "rpc.call";

    private const string PluginAnswer = "plugin answer";

    private static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(100);

    private static readonly TimeSpan ClientWindow = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan ShortCallWindow = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LongCallWindow = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);

    [Test]
    public async Task An_Ordinary_Call_Should_Be_Cut_When_The_Default_Window_Passes()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, clientWindow: null, callWindow: null);

        await scenario.AssertCutExactlyAtAsync(DefaultWindow);
    }

    /// <summary><see cref="HttpClient"/> reports such a failure as a cancellation; the SDK's own transport runs without one.</summary>
    [Test]
    public async Task A_Connection_That_The_Window_Breaks_Should_Report_The_Window()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, ClientWindow, callWindow: null, breaksWhenCut: true);

        await scenario.AssertCutExactlyAtAsync(ClientWindow);
    }

    [Test]
    public async Task An_Ordinary_Call_Should_Be_Cut_When_The_Client_Window_Passes()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, ClientWindow, callWindow: null);

        await scenario.AssertCutExactlyAtAsync(ClientWindow);
    }

    [Test]
    public async Task A_Shorter_Call_Window_Should_Win_Over_The_Client_Window()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, ClientWindow, ShortCallWindow);

        await scenario.AssertCutExactlyAtAsync(ShortCallWindow);
    }

    [Test]
    public async Task A_Longer_Call_Window_Should_Win_Over_The_Client_Window()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, ClientWindow, LongCallWindow);

        await scenario.AssertCutExactlyAtAsync(LongCallWindow);
    }

    [Test]
    public async Task An_Infinite_Call_Window_Should_Lift_The_Window_Of_An_Ordinary_Call()
    {
        await using var scenario = StartHangingCall(OrdinaryOperation, ClientWindow, Timeout.InfiniteTimeSpan);

        await scenario.AssertNeverCutAsync();
    }

    /// <summary>A long poll waits for work, so a client-wide window does not cut it; the caller's token ends it.</summary>
    [Test]
    public async Task A_Long_Poll_Should_Outlast_The_Client_Window_Until_The_Caller_Cancels()
    {
        await using var scenario = StartHangingCall(LongPollOperation, ClientWindow, callWindow: null);

        await scenario.AssertNeverCutAsync();
    }

    [Test]
    public async Task A_Long_Poll_Should_Outlast_The_Default_Window_Until_The_Caller_Cancels()
    {
        await using var scenario = StartHangingCall(LongPollOperation, clientWindow: null, callWindow: null);

        await scenario.AssertNeverCutAsync();
    }

    [Test]
    public async Task A_Long_Poll_Should_Be_Cut_When_Its_Call_Window_Passes()
    {
        await using var scenario = StartHangingCall(LongPollOperation, ClientWindow, ShortCallWindow);

        await scenario.AssertCutExactlyAtAsync(ShortCallWindow);
    }

    [Test]
    public async Task An_Rpc_Call_Should_Complete_With_Its_Answer_After_The_Client_Window_Passes()
    {
        var time = new ManualTimeProvider();
        using var handler = new HoldingHandler();
        using var httpClient = new HttpClient(handler, disposeHandler: false);
        using var pipeline = PipelineFactory.Create(httpClient, networkTimeout: ClientWindow, time: time);
        var adapter = new RecordingResponseAdapter();
        var call = pipeline.ExecuteAsync(RpcOperation, HttpMethod.Post, "/api/rpc/test/method", adapter, null, CancellationToken.None);
        var sentUnder = await handler.WaitForSendAsync(HangGuard.Bound);

        time.Advance(ClientWindow + OneTick);
        await Assert.That(sentUnder.IsCancellationRequested).IsFalse();

        using var answer = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(PluginAnswer),
        };
        handler.Answer(answer);
        _ = await call.WaitAsync(HangGuard.Bound, CancellationToken.None);
        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(PluginAnswer);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TranscribeAudioAsync_Should_Complete_After_The_Implicit_Windows_Pass(bool configureClientWindow)
    {
        using var body = new GatedStream(Encoding.UTF8.GetBytes(GenerateData.TranscriptJson), chunkCount: 1);
        using var answer = BufferedAnswer(body, "application/json");
        await using var scenario = StartTranscription(configureClientWindow ? ClientWindow : null);
        var sentUnder = await scenario.WaitForSendAsync();

        var pastBothWindows = ClientWindow + OneTick;
        scenario.Time.Advance(pastBothWindows);
        await Assert.That(sentUnder.IsCancellationRequested).IsFalse();
        await Assert.That(scenario.Call.IsCompleted).IsFalse();

        scenario.Answer(answer);
        await scenario.WaitForReadAsync(body);
        scenario.Time.Advance(pastBothWindows);
        body.Release();

        var response = await Assert.That(scenario.Call.WaitAsync(HangGuard.Bound, CancellationToken.None)).ThrowsNothing();
        await Assert.That(response!.GenerateTranscription.Text).IsEqualTo(GenerateData.TranscriptText);
    }

    [Test]
    public async Task TranscribeAudioAsync_Should_Keep_The_Callers_Token_When_Cancelled()
    {
        await using var scenario = StartTranscription(ClientWindow);
        var sentUnder = await scenario.WaitForSendAsync();
        scenario.Time.Advance(ClientWindow + OneTick);
        await Assert.That(sentUnder.IsCancellationRequested).IsFalse();
        await Assert.That(scenario.Call.IsCompleted).IsFalse();

        await scenario.Caller.CancelOnWorkerAsync();

        await Assert.That(sentUnder.IsCancellationRequested).IsTrue();
        var failure = await Assert.That(scenario.Call.WaitAsync(HangGuard.Bound, CancellationToken.None))
            .ThrowsExactly<OperationCanceledException>();
        await Assert.That(failure!.CancellationToken).IsEqualTo(scenario.Caller.Token);
    }

    [Test]
    public async Task TranscribeAudioAsync_Should_Use_The_Explicit_Window_When_Headers_Are_Set()
    {
        var options = new OpenCodeRequestOptions
        {
            NetworkTimeout = ShortCallWindow,
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Trace"] = "call" },
        };
        await using var scenario = StartTranscription(ClientWindow, options);

        await scenario.AssertCutExactlyAtAsync(ShortCallWindow);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GenerateSpeechAsync_Should_Cut_A_Stalled_Send_At_The_Ordinary_Window(bool configureClientWindow)
    {
        await using var scenario = StartSpeech(configureClientWindow ? ClientWindow : null);

        await scenario.AssertCutExactlyAtAsync(configureClientWindow ? ClientWindow : DefaultWindow);
    }

    [Test]
    public async Task GenerateSpeechAsync_Should_Buffer_Audio_That_Keeps_Progressing()
    {
        var audio = GenerateData.SpeechBytes();
        using var body = new GatedStream(audio, chunkCount: 2);
        using var answer = BufferedAnswer(body, GenerateData.AudioContentType);
        await using var scenario = StartSpeech(ClientWindow);
        var started = scenario.Time.GetUtcNow();
        await scenario.WaitForSendAsync();

        var justBeforeExpiry = ClientWindow - OneTick;
        scenario.Time.Advance(justBeforeExpiry);
        scenario.Answer(answer);
        for (var chunk = 0; chunk < 2; chunk++)
        {
            await scenario.WaitForReadAsync(body);
            scenario.Time.Advance(justBeforeExpiry);
            body.Release();
        }

        var response = await Assert.That(scenario.Call.WaitAsync(HangGuard.Bound, CancellationToken.None)).ThrowsNothing();
        await Assert.That(scenario.Time.GetUtcNow() - started).IsGreaterThan(ClientWindow + ClientWindow);
        await Assert.That(response!.Content.ToArray()).IsEquivalentTo(audio, CollectionOrdering.Matching);
        await Assert.That(response.ContentType).IsEqualTo(GenerateData.AudioContentType);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GenerateSpeechAsync_Should_Cut_A_Stalled_Body_After_A_Fresh_Window(bool overrideClientWindow)
    {
        using var body = new GatedStream(GenerateData.SpeechBytes(), chunkCount: 2);
        using var answer = BufferedAnswer(body, GenerateData.AudioContentType);
        var options = overrideClientWindow ? new OpenCodeRequestOptions { NetworkTimeout = ShortCallWindow } : null;
        var window = overrideClientWindow ? ShortCallWindow : ClientWindow;
        await using var scenario = StartSpeech(ClientWindow, options);
        await scenario.WaitForSendAsync();
        scenario.Answer(answer);

        await scenario.WaitForReadAsync(body);
        scenario.Time.Advance(TimeSpan.FromTicks(window.Ticks / 2));
        body.Release();
        await scenario.WaitForReadAsync(body);

        await Assert.That(scenario.Time.ArmedIn(window)).IsEqualTo(1);
        scenario.Time.Advance(window - OneTick);
        await Assert.That(scenario.Time.ArmedIn(OneTick)).IsEqualTo(1);
        await Assert.That(scenario.Call.IsCompleted).IsFalse();
        scenario.Time.Advance(OneTick);

        var failure = await Assert.That(scenario.Call.WaitAsync(HangGuard.Bound, CancellationToken.None))
            .Throws<OpenCodeTransportException>();
        await Assert.That(failure!.Message).IsEqualTo("The opencode response body could not be read.");
        await Assert.That(scenario.Caller.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task The_Long_Polls_Should_Be_The_Operations_That_Hold_Their_Headers_Until_The_Work_Ends()
    {
        // Every listed operation's traits, in any order; HandWrittenTransportTableTests catches an added id.
        var expected = new Dictionary<string, OperationTraits>(StringComparer.Ordinal)
        {
            ["event.subscribe"] = new(Reconnects: true, HasNoNetworkWindow: false),
            ["experimental.generate.decisions"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["experimental.generate.image"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["experimental.generate.speech"] = default,
            ["experimental.generate.text"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["experimental.generate.transcription"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["experimental.session.wait"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["rpc.call"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["session.command"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["session.generate"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["session.shell"] = new(Reconnects: false, HasNoNetworkWindow: true),
            ["not.an.operation"] = default,
        };

        await Assert.That(expected.Keys.ToDictionary(static id => id, OperationTraits.Lookup, StringComparer.Ordinal)).IsEquivalentTo(expected, CollectionOrdering.Any);
    }

    /// <summary>Minus one millisecond is <see cref="Timeout.InfiniteTimeSpan"/> itself, so the negative case is minus two.</summary>
    [Test]
    [Arguments(0L)]
    [Arguments(-TimeSpan.TicksPerMillisecond * 2)]
    [Arguments((int.MaxValue * TimeSpan.TicksPerMillisecond) + 1)]
    public async Task Options_Should_Refuse_A_Window_No_Timer_Can_Run(long ticks)
    {
        var value = TimeSpan.FromTicks(ticks);

        var client = await Assert.That(() => new OpenCodeClientOptions { NetworkTimeout = value }).Throws<ArgumentOutOfRangeException>();
        var call = await Assert.That(() => new OpenCodeRequestOptions { NetworkTimeout = value }).Throws<ArgumentOutOfRangeException>();
        await Assert.That(client!.ParamName).IsEqualTo("value");
        await Assert.That(call!.ParamName).IsEqualTo("value");
    }

    /// <summary>The refusal explains both the finite range and the explicit way to remove the window.</summary>
    [Test]
    public async Task Options_Should_Report_The_Exact_Network_Timeout_Refusal() =>
        await OptionRefusal.AssertAsync(() => _ = new OpenCodeClientOptions { NetworkTimeout = TimeSpan.Zero }, TimeSpan.Zero,
            "The network timeout must be above zero and at most int.MaxValue milliseconds, or Timeout.InfiniteTimeSpan.", "value");

    [Test]
    [Arguments(1L)]
    [Arguments(int.MaxValue * TimeSpan.TicksPerMillisecond)]
    [Arguments(-TimeSpan.TicksPerMillisecond)]
    public async Task Options_Should_Accept_A_Window_A_Timer_Can_Run(long ticks)
    {
        var value = TimeSpan.FromTicks(ticks);

        await Assert.That(new OpenCodeClientOptions { NetworkTimeout = value }.NetworkTimeout).IsEqualTo(value);
        await Assert.That(new OpenCodeRequestOptions { NetworkTimeout = value }.NetworkTimeout).IsEqualTo(value);
    }

    private static HangingScenario<TestResponse> StartHangingCall(
        string operationId, TimeSpan? clientWindow, TimeSpan? callWindow, bool breaksWhenCut = false)
    {
        var options = callWindow is null ? null : new OpenCodeRequestOptions { NetworkTimeout = callWindow };
        return new(clientWindow, (pipeline, caller) =>
            pipeline.ExecuteAsync(operationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options, caller), breaksWhenCut);
    }

    private static HangingScenario<ExperimentalGenerateTranscriptionResponse> StartTranscription(
        TimeSpan? clientWindow, OpenCodeRequestOptions? options = null) =>
        new(clientWindow, (pipeline, caller) =>
            new ExperimentalClient(pipeline).TranscribeAudioAsync(GenerateData.TranscriptionRequest, options, caller));

    private static HangingScenario<ExperimentalGenerateSpeechResponse> StartSpeech(
        TimeSpan? clientWindow, OpenCodeRequestOptions? options = null) =>
        new(clientWindow, (pipeline, caller) => new ExperimentalClient(pipeline).GenerateSpeechAsync(GenerateData.SpeechRequest, options, caller));

    private static HttpResponseMessage BufferedAnswer(GatedStream body, string contentType)
    {
        var content = new StreamContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static class GenerateData
    {
        public const string TranscriptText = "the transcript";

        public const string TranscriptJson = "{\"data\":{\"text\":\"" + TranscriptText + "\"}}";

        public const string AudioContentType = "audio/mpeg";

        private static readonly ModelRef AudioModel = new() { ProviderId = "test-provider", Id = "test-audio-model" };

        public static readonly ExperimentalGenerateTranscriptionRequest TranscriptionRequest = new()
        {
            Model = AudioModel,
            Audio = new GenerateFile { Data = "AAEC", Mime = AudioContentType },
        };

        public static readonly ExperimentalGenerateSpeechRequest SpeechRequest = new()
        {
            Model = AudioModel,
            Text = "read this aloud",
        };

        public static byte[] SpeechBytes() => [0xFF, 0xFB, 0x80, 0x00];
    }

    /// <summary>
    /// A server that holds its answer and a pipeline on a manual clock. The window cancels the
    /// handler's send token synchronously when it passes, so that token is the exact witness of a cut.
    /// </summary>
    private sealed class HangingScenario<TResponse> : IAsyncDisposable
    {
        private readonly HoldingHandler _handler;
        private readonly HttpMessageInvoker _httpClient;
        private readonly Pipeline _pipeline;

        public HangingScenario(TimeSpan? clientWindow, Func<Pipeline, CancellationToken, Task<TResponse>> start, bool breaksWhenCut = false)
        {
            _handler = new HoldingHandler(breaksWhenCut);
            _httpClient = breaksWhenCut ? new HttpMessageInvoker(_handler, disposeHandler: false) : TransportPolicy.CreateHttpClient(_handler);
            _pipeline = PipelineFactory.Create(_httpClient, networkTimeout: clientWindow, time: Time);
            Call = start(_pipeline, Caller.Token);
        }

        public ManualTimeProvider Time { get; } = new();

        public CancellationTokenSource Caller { get; } = new();

        public Task<TResponse> Call { get; }

        public Task<CancellationToken> WaitForSendAsync() => _handler.WaitForSendAsync(HangGuard.Bound);

        public void Answer(HttpResponseMessage answer) => _handler.Answer(answer);

        public async Task WaitForReadAsync(GatedStream body)
        {
            var observer = new CancellationTokenSource();
            // The race owns the hang guard; the observer cancels a read that did not win.
            var read = body.WaitForReadOrCanceledAsync(Timeout.InfiniteTimeSpan, observer.Token);
            var race = Task.WhenAny(read, Call);
            try
            {
                var first = await race.WaitAsync(HangGuard.Bound, CancellationToken.None);
                if (first == Call)
                {
                    // If the exchange failed before this gate, report its failure at once.
                    _ = await Assert.That(Call).ThrowsNothing();
                    await Assert.That(first).IsSameReferenceAs(read);
                }

                _ = await read;
            }
            finally
            {
                // On every exit, a guard timeout or a faulted cancel included, the read settles before its observer is disposed.
                try
                {
                    if (!read.IsCompleted)
                    {
                        await observer.CancelOnWorkerAsync();
                    }
                }
                finally
                {
                    _ = await Task.WhenAny(read);
                    _ = read.Exception;
                    observer.Dispose();
                }
            }
        }

        /// <summary>One tick before the window the exchange is whole; at the window it is cut and the call fails as a transport failure.</summary>
        public async Task AssertCutExactlyAtAsync(TimeSpan window)
        {
            var sentUnder = await WaitForSendAsync();
            Time.Advance(window - OneTick);
            await Assert.That(sentUnder.IsCancellationRequested).IsFalse();
            Time.Advance(OneTick);

            await Assert.That(sentUnder.IsCancellationRequested).IsTrue();
            var failure = await Assert.That(Call.WaitAsync(HangGuard.Bound, CancellationToken.None)).Throws<OpenCodeTransportException>();
            await Assert.That(failure!.Message).IsEqualTo("The opencode server did not respond within the transport timeout.");
            await Assert.That(Caller.IsCancellationRequested).IsFalse();
        }

        /// <summary>Far past every finite window the exchange is whole, and only the caller's token ends it.</summary>
        public async Task AssertNeverCutAsync()
        {
            var sentUnder = await WaitForSendAsync();
            Time.Advance(TimeSpan.FromTicks(LongCallWindow.Ticks * 100));
            await Assert.That(sentUnder.IsCancellationRequested).IsFalse();
            await Caller.CancelOnWorkerAsync();

            await Assert.That(sentUnder.IsCancellationRequested).IsTrue();
            await Assert.That(Call.WaitAsync(HangGuard.Bound, CancellationToken.None)).Throws<OperationCanceledException>();
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                try
                {
                    await Caller.CancelOnWorkerAsync().WaitAsync(HangGuard.Bound, CancellationToken.None);
                }
                finally
                {
                    // End the exchange even if caller cancellation failed to reach the transport.
                    _pipeline.Dispose();
                    var completion = Task.WhenAny(Call);
                    _ = await completion.WaitAsync(HangGuard.Bound, CancellationToken.None);
                    _ = Call.Exception;
                }
            }
            finally
            {
                _httpClient.Dispose();
                _handler.Dispose();
                Caller.Dispose();
            }
        }
    }

    /// <summary>
    /// Holds its answer until the test releases one or the exchange is cancelled, as a server busy
    /// with long work does, and reports the token the exchange was sent under. When it breaks, the
    /// cancelled exchange fails as a torn connection does.
    /// </summary>
    private sealed class HoldingHandler(bool breaksWhenCut = false) : HttpMessageHandler
    {
        private readonly Channel<CancellationToken> _received = Channel.CreateUnbounded<CancellationToken>();
        private readonly Channel<HttpResponseMessage> _answer = Channel.CreateUnbounded<HttpResponseMessage>();

        /// <summary>Completes with the token of the first exchange the handler receives.</summary>
        public Task<CancellationToken> WaitForSendAsync(TimeSpan hangGuard) => _received.Reader.ReadAsync().AsTask().WaitAsync(hangGuard);

        /// <summary>Releases the held answer to the waiting exchange.</summary>
        public void Answer(HttpResponseMessage answer) => _ = _answer.Writer.TryWrite(answer);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _ = _received.Writer.TryWrite(cancellationToken);
            try
            {
                return await _answer.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (breaksWhenCut)
            {
                throw new HttpRequestException("The connection broke.", exception);
            }
        }
    }
}
