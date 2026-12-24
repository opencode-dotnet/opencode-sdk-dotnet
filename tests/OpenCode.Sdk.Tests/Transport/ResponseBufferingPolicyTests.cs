using System.Buffers;
using System.Net;
using System.Text;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Support;
using OpenCode.Sdk.Tests.Transport.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Transport;

public sealed class ResponseBufferingPolicyTests
{
    private const string OperationId = "test.operation";

#if !NET // On net8.0+ DefaultPool is Shared itself.
    [Test]
    [Arguments(1_536 * 1024, true)]
    [Arguments(64 * 1024, false)]
    [Arguments(1_048_576, false)]
    public async Task DownlevelResponsePool_Should_Route_Rents_And_Returns_By_Size(int minimumLength, bool useLargePool)
    {
        var shared = new TrackingByteArrayPool();
        var large = new TrackingByteArrayPool();
        var pool = new ResponseBufferingPolicy.DownlevelResponsePool(shared, large);

        var bytes = pool.Rent(minimumLength);
        pool.Return(bytes, clearArray: true);

        var selected = useLargePool ? large : shared;
        var unused = useLargePool ? shared : large;
        await Assert.That(selected.RentCount).IsEqualTo(1);
        await Assert.That(selected.ReturnCount).IsEqualTo(1);
        await Assert.That(selected.RequestedLengths).IsEquivalentTo([minimumLength], CollectionOrdering.Matching);
        await Assert.That(unused.RentCount).IsEqualTo(0);
        await Assert.That(unused.ReturnCount).IsEqualTo(0);
        await Assert.That(bytes[0]).IsEqualTo((byte)0);
    }

    [Test]
    public async Task DownlevelResponsePool_Should_Reuse_An_Array_Above_One_MiB()
    {
        var pool = new ResponseBufferingPolicy.DownlevelResponsePool(
            ArrayPool<byte>.Shared, ArrayPool<byte>.Create(16 * 1024 * 1024, 2));
        var first = pool.Rent(1_536 * 1024);
        pool.Return(first);
        var second = pool.Rent(1_536 * 1024);
        pool.Return(second);

        await Assert.That(second).IsSameReferenceAs(first);
    }

    [Test]
    public async Task DefaultPool_Should_Retain_Two_Arrays_At_The_64_MiB_Ceiling()
    {
        var pool = ResponseBufferingPolicy.DefaultPool;
        var first = pool.Rent(64 * 1024 * 1024);
        pool.Return(first);
        var second = pool.Rent(64 * 1024 * 1024);
        pool.Return(second);

        await Assert.That(second).IsSameReferenceAs(first);

        var firstAboveCeiling = pool.Rent((64 * 1024 * 1024) + 1);
        pool.Return(firstAboveCeiling);
        var secondAboveCeiling = pool.Rent((64 * 1024 * 1024) + 1);
        pool.Return(secondAboveCeiling);

        await Assert.That(secondAboveCeiling).IsNotSameReferenceAs(firstAboveCeiling);

        var a = pool.Rent(64 * 1024 * 1024);
        var b = pool.Rent(64 * 1024 * 1024);
        var c = pool.Rent(64 * 1024 * 1024);
        pool.Return(c);
        pool.Return(b);
        pool.Return(a);

        var x = pool.Rent(64 * 1024 * 1024);
        var y = pool.Rent(64 * 1024 * 1024);
        var z = pool.Rent(64 * 1024 * 1024);
        pool.Return(x);
        pool.Return(y);
        pool.Return(z);

        await Assert.That(x).IsSameReferenceAs(b);
        await Assert.That(y).IsSameReferenceAs(c);
        await Assert.That(z).IsNotSameReferenceAs(a);
        await Assert.That(z).IsNotSameReferenceAs(b);
        await Assert.That(z).IsNotSameReferenceAs(c);
    }
#endif

    [Test]
    public async Task DefaultPool_Should_Use_The_Target_Framework_Pool()
    {
#if NET
        await Assert.That(ResponseBufferingPolicy.DefaultPool).IsSameReferenceAs(ArrayPool<byte>.Shared);
#else
        await Assert.That(ResponseBufferingPolicy.DefaultPool).IsTypeOf<ResponseBufferingPolicy.DownlevelResponsePool>();
#endif
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public Task ProcessAsync_Should_Preserve_The_Caller_Token_During_A_Buffered_Read(bool disposalInduced) =>
        AssertBufferedInterruptionAsync(disposalInduced, disposeClient: false, cancelCaller: true);

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public Task ExecuteAsync_Should_Report_Client_Disposal_During_A_Buffered_Read(bool disposalInduced, bool cancelCaller) =>
        AssertBufferedInterruptionAsync(disposalInduced, disposeClient: true, cancelCaller);

    private static async Task AssertBufferedInterruptionAsync(bool disposalInduced, bool disposeClient, bool cancelCaller)
    {
        var pool = new TrackingByteArrayPool();
        using var caller = new CancellationTokenSource();
        using var body = new GatedStream([0x41], chunkCount: 1);
        using var interrupted = new InterruptedBufferingContent();
        using HttpContent content = disposalInduced ? interrupted : new StreamContent(body);
        using var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, bufferPool: pool);

        if (!disposeClient)
        {
            var execution = pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info",
                new RecordingResponseAdapter(), options: null, caller.Token);
            OperationCanceledException? canceled = null;
            try
            {
                await WaitForBufferedReadAsync(disposalInduced, interrupted, body);
            }
            finally
            {
                await caller.CancelOnWorkerAsync();
                try
                {
                    _ = await execution.WaitAsync(HangGuard.Bound);
                }
                catch (OperationCanceledException exception)
                {
                    canceled = exception;
                }
            }

            await Assert.That(canceled).IsNotNull();
            await Assert.That(canceled!.CancellationToken).IsEqualTo(caller.Token);
            await Assert.That(canceled.InnerException).IsNotNull();
        }
        else
        {
            var execution = PipelineStreamTests.CaptureFailureAsync(() => pipeline.ExecuteAsync(
                OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, caller.Token));
            Exception? failure;
            try
            {
                await WaitForBufferedReadAsync(disposalInduced, interrupted, body);
                if (cancelCaller)
                {
                    await caller.CancelOnWorkerAsync();
                }

                pipeline.Dispose();
                failure = await execution.WaitAsync(HangGuard.Bound);
            }
            finally
            {
                await caller.CancelOnWorkerAsync();
                _ = await execution.WaitAsync(HangGuard.Bound);
            }

            await PipelineStreamTests.AssertInterruptionAsync(failure, cancelCaller, caller.Token);
        }

        if (disposalInduced)
        {
            await interrupted.ReadCompleted.WaitAsync(HangGuard.Bound);
            await Assert.That(interrupted.IsDisposed).IsTrue();
        }

        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    private static Task WaitForBufferedReadAsync(bool disposalInduced, InterruptedBufferingContent interrupted, GatedStream body) =>
        disposalInduced ? interrupted.ReadStarted.WaitAsync(HangGuard.Bound) : body.WaitForReadAsync(HangGuard.Bound);

    [Test]
    public async Task ExecuteAsync_Should_Grow_And_Return_Every_Array_For_An_Undeclared_Length()
    {
        var payload = "{\"value\":\"" + new string('x', 2048) + "\"}";
        var pool = new TrackingByteArrayPool();
        using var content = new StreamContent(ChunkedStream.OfBytes(payload, chunkSize: payload.Length / 4));
        using var scenario = PipelineScenario.Buffering(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
        }, bufferPool: pool);
        var adapter = new RecordingResponseAdapter();

        _ = await scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        // No declared length starts the buffer small, so a 2 KB body forces the
        // grow-and-copy path; every rented array must still come back exactly once.
        await Assert.That(adapter.AdaptedRawBody).IsEqualTo(payload);
        await Assert.That(pool.RentCount).IsGreaterThan(1);
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_Should_Return_The_Array_When_The_Body_Faults_Mid_Copy()
    {
        var pool = new TrackingByteArrayPool();
        using var handler = new RecordingHttpHandler(static _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new FaultingStream(Encoding.UTF8.GetBytes("{\"healthy\":"))),
        });
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, bufferPool: pool);

        _ = await Assert
            .That(async () => _ = await pipeline.ExecuteAsync(OperationId,
                HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, CancellationToken.None))
            .Throws<OpenCodeTransportException>();

        await Assert.That(pool.RentCount).IsGreaterThan(0);
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    /// <summary>
    /// The read fills its array only when it ends. A cancellation that gave the array back earlier would let
    /// that read write into the array of another call.
    /// </summary>
    [Test]
    public async Task ExecuteAsync_Should_Keep_The_Array_Until_An_Interrupted_Read_Has_Ended()
    {
        const byte written = 0x41;
        var returned = new List<byte>();
        var pool = new TrackingByteArrayPool(onReturn: array => returned.Add(array[0]));
        using var caller = new CancellationTokenSource();
        using var body = new GatedStream([written], chunkCount: 1, ignoresToken: true);
        using var content = new StreamContent(body);
        using var scenario = PipelineScenario.Buffering(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }, bufferPool: pool);
        var execution = PipelineStreamTests.CaptureFailureAsync(() => scenario.Pipeline.ExecuteAsync(
            OperationId, HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, caller.Token));

        await body.WaitForReadAsync(HangGuard.Bound);
        await caller.CancelOnWorkerAsync();

        await Assert.That(execution.IsCompleted).IsFalse();
        await Assert.That(pool.OutstandingCount).IsEqualTo(1);

        body.Release();
        _ = await execution.WaitAsync(HangGuard.Bound);

        await Assert.That(returned).IsEquivalentTo([written], CollectionOrdering.Matching);
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    /// <summary>The next read after an interruption returns 0 bytes instead of failing, as .NET's own handler can for a chunked body.</summary>
    [Test]
    [Arguments("caller", typeof(OperationCanceledException))]
    [Arguments("window", typeof(OpenCodeTransportException))]
    [Arguments("client", typeof(ObjectDisposedException))]
    public async Task ExecuteAsync_Should_Not_Take_An_Interrupted_Body_As_Complete(string interruption, Type expected)
    {
        var time = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        using var body = new GatedStream(Encoding.UTF8.GetBytes("{\"healthy\":"), chunkCount: 1, ignoresToken: true);
        using var content = new StreamContent(body);
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }, time: time);
        var execution = scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info",
            new RecordingResponseAdapter(), options: null, caller.Token);

        await body.WaitForReadAsync(HangGuard.Bound);
        await (interruption switch
        {
            "caller" => caller.CancelOnWorkerAsync(),
            "window" => Task.Run(() => time.Advance(NetworkTimeouts.DefaultNetworkTimeout)),
            _ => Task.Run(scenario.Pipeline.Dispose),
        });
        body.Release();

        var failure = await Assert.That(execution.WaitAsync(HangGuard.Bound)).Throws<Exception>();
        await Assert.That(failure!.GetType()).IsEqualTo(expected);
    }

    [Test]
    [NotInParallel]
    public async Task ExecuteAsync_Should_Own_No_Arrays_After_Caller_Cancellation()
    {
        var pool = new TrackingByteArrayPool();
        using var callerCancellation = new CancellationTokenSource();
        using var content = new BlockingContent();
        using var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
        });
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, bufferPool: pool);

        var execution = pipeline.ExecuteAsync(OperationId,
            HttpMethod.Get, "/api/info", new RecordingResponseAdapter(), options: null, callerCancellation.Token);
        await content.ReadStarted.WaitAsync(TimeSpan.FromSeconds(1));
        await callerCancellation.CancelOnWorkerAsync();

        OperationCanceledException? cancellation = null;
        try
        {
            _ = await execution;
        }
        catch (OperationCanceledException exception)
        {
            cancellation = exception;
        }

        await Assert.That(cancellation).IsNotNull();
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_Should_Buffer_An_Empty_Body_Without_Leaking()
    {
        var pool = new TrackingByteArrayPool();
        using var handler = new RecordingHttpHandler(static _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([]),
        });
        using var httpClient = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(httpClient, bufferPool: pool);
        var adapter = new RecordingResponseAdapter();

        _ = await pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info", adapter, options: null, CancellationToken.None);

        await Assert.That(adapter.AdaptedRawBody).IsEmpty();
        await Assert.That(pool.OutstandingCount).IsEqualTo(0);
    }

    /// <summary>
    /// A pipeline built without a pool reads a declared 1.5 MiB body into a pooled 2 MiB bucket on
    /// every target. Downlevel, the package's shared pool would hand back an unpooled array of exactly
    /// the declared length plus the end-of-stream probe byte.
    /// </summary>
    [Test]
    public async Task ExecuteAsync_Should_Read_A_Body_Above_One_MiB_Into_A_Pooled_Bucket_By_Default()
    {
        const int declaredLength = 1_536 * 1024;
        using var body = new GatedStream([0x41], chunkCount: 1);
        using var content = new StreamContent(body);
        content.Headers.ContentLength = declaredLength;
        // No pool is injected: the pipeline's own default is the subject.
        using var scenario = PipelineScenario.Responding(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        var execution = scenario.Pipeline.ExecuteAsync(OperationId, HttpMethod.Get, "/api/info",
            new RecordingResponseAdapter(), options: null, CancellationToken.None);

        var capacity = await body.WaitForReadAsync(HangGuard.Bound);
        body.Release();
        _ = await execution.WaitAsync(HangGuard.Bound);

        await Assert.That(capacity).IsEqualTo(2 * 1024 * 1024);
    }

}
