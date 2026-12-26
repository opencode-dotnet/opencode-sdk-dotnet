using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;
using OpenCode.Sdk.Tests.Transport.Support;

using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Transport;

/// <summary>
/// A raw-byte body is the caller's stream: the SDK reads it once from where it stands, never
/// disposes or rewinds it, declares a length only when the stream knows it, and bounds the upload
/// by progress the way the pipeline bounds a download.
/// </summary>
public sealed class CallerStreamContentTests
{
    private const string OperationId = "test.operation";

    [Test]
    public async Task ExecuteAsync_Should_Send_The_Stream_From_Its_Position_Without_Disposing_Or_Rewinding_It()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient);
        using var source = new MemoryStream([0x00, 0x01, 0x02, 0xFF, 0xFE, 0x0A]);
        source.Position = 2;

        _ = await pipeline.ExecuteAsync(OperationId,
            HttpMethod.Post, "/api/experimental/fs/write?path=a.bin", source, new RecordingResponseAdapter(), options: null,
            CancellationToken.None);

        var recorded = handler.Requests.Single();
        await Assert.That(recorded.ContentType).IsEqualTo("application/octet-stream");
        await Assert.That(recorded.ContentLength).IsEqualTo(4);
        await Assert.That(recorded.BodyBytes!).IsEquivalentTo(new byte[] { 0x02, 0xFF, 0xFE, 0x0A }, CollectionOrdering.Matching);
        await Assert.That(source.CanRead).IsTrue();
        await Assert.That(source.Position).IsEqualTo(6);
    }

    [Test]
    [Arguments(3, 5)]
    [Arguments(3, 3)]
    [Arguments(0, 0)]
    [Arguments(0, 5)]
    public async Task ExecuteAsync_Should_Send_Zero_Bytes_When_The_Stream_Position_Is_Past_Its_End(int length, int position)
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient);
        using var source = new MemoryStream(new byte[length]);
        source.Position = position;

        _ = await SendUploadAsync(pipeline, source);

        var recorded = handler.Requests.Single();
        await Assert.That(recorded.ContentLength).IsEqualTo(0);
        await Assert.That(recorded.BodyBytes).IsNotNull();
        await Assert.That(recorded.BodyBytes!).IsEmpty();
        await Assert.That(source.Position).IsEqualTo(position);
        await Assert.That(source.CanRead).IsTrue();
    }

    private static Task<TestResponse> SendUploadAsync(Pipeline pipeline, Stream source) =>
        pipeline.ExecuteAsync(OperationId, HttpMethod.Post, "/api/experimental/fs/write?path=a.bin",
            source, new RecordingResponseAdapter(), options: null, CancellationToken.None);

    [Test]
    public async Task ExecuteAsync_Should_Send_A_Non_Seekable_Stream_Without_A_Declared_Length()
    {
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient);
        using var source = new ForwardOnlyStream([0x41, 0x42, 0x43]);

        _ = await pipeline.ExecuteAsync(OperationId,
            HttpMethod.Post, "/api/experimental/fs/write?path=a.txt", source, new RecordingResponseAdapter(), options: null,
            CancellationToken.None);

        var recorded = handler.Requests.Single();
        await Assert.That(recorded.ContentLength).IsNull();
        await Assert.That(recorded.BodyBytes!).IsEquivalentTo(new byte[] { 0x41, 0x42, 0x43 }, CollectionOrdering.Matching);
    }

    /// <summary>A redirect or a retry in a caller-supplied handler would need the bytes again.</summary>
    [Test]
    public async Task Content_Should_Refuse_A_Second_Send()
    {
        using var message = new PipelineMessage
        {
            NetworkTimeout = NetworkTimeouts.DefaultNetworkTimeout,
            Request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:4096/"),
        };
        using var source = new MemoryStream([0x01, 0x02]);
        using var content = new CallerStreamContent(source, message);
        using var first = new MemoryStream();
        using var second = new MemoryStream();

        await content.CopyToAsync(first);

        _ = await Assert.That(async () => await content.CopyToAsync(second)).Throws<InvalidOperationException>();
        await Assert.That(first.ToArray()).IsEquivalentTo(new byte[] { 0x01, 0x02 }, CollectionOrdering.Matching);
    }

    /// <summary>
    /// Under progress semantics a slow upload that keeps moving survives: every chunk goes out just
    /// inside the window, and the upload as a whole outlives it several times over. The window runs
    /// on the test's clock, which moves only while the next read of the caller's stream waits, so no
    /// scheduling delay counts.
    /// </summary>
    [Test]
    [Timeout(120_000)]
    public async Task ExecuteAsync_Should_Keep_A_Trickling_Upload_That_Outlives_The_Window(CancellationToken cancellationToken)
    {
        // Far beyond the hang guard, so only the test's clock can pass the window, never the host's.
        var window = TimeSpan.FromMinutes(2);
        var time = new ManualTimeProvider();
        var started = time.GetUtcNow();
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, networkTimeout: window, time: time);
        using var source = new GatedStream([.. Enumerable.Range(0, 12).Select(static value => (byte)value)], chunkCount: 12);

        var delivering = DeliverChunksAsync();
        _ = await pipeline.ExecuteAsync(OperationId,
            HttpMethod.Post, "/api/experimental/fs/write?path=a.txt", source, new RecordingResponseAdapter(), options: null,
            cancellationToken);
        await delivering;

        await Assert.That(handler.Requests.Single().BodyBytes!.Count).IsEqualTo(12);
        await Assert.That(time.GetUtcNow() - started).IsGreaterThan(TimeSpan.FromTicks(window.Ticks * 3));

        async Task DeliverChunksAsync()
        {
            for (var chunk = 0; chunk < 12; chunk++)
            {
                await source.WaitForReadAsync(HangGuard.Bound);
                time.Advance(window - TimeSpan.FromTicks(1));
                source.Release();
            }
        }
    }

    [Test]
    public async Task ExecuteAsync_Should_Fail_A_Stalled_Upload_At_The_Progress_Window()
    {
        var window = TimeSpan.FromMinutes(2);
        var time = new ManualTimeProvider();
        using var handler = new RecordingHttpHandler();
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, networkTimeout: window, time: time);
        using var source = new BlockingStream([0x00]);

        // The prepared byte and its write complete synchronously; the next read is the first yield.
        var assertion = AssertStalledAsync();
        await time.WaitForTimerAsync(HangGuard.Bound);
        time.Advance(window);
        await assertion;

        async Task AssertStalledAsync()
        {
            _ = await Assert
                .That(async () => _ = await pipeline.ExecuteAsync(OperationId,
                    HttpMethod.Post, "/api/experimental/fs/write?path=a.txt", source, new RecordingResponseAdapter(), options: null,
                    CancellationToken.None).WaitAsync(HangGuard.Bound))
                .Throws<OpenCodeTransportException>();
        }
    }

    /// <summary>A readable stream that can neither seek nor report a length.</summary>
    private sealed class ForwardOnlyStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
