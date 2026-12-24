using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// A download of raw bytes, <c>experimental.blob.content</c>, whose success is the body itself and
/// no JSON. The response declares its length, as the server's does.
/// </summary>
/// <remarks>
/// The allocation amplification of <see cref="GetBlobContentAsync"/> is the bytes allocated for each
/// byte of the file; one of them is the array the caller receives. The raw row drains the same
/// response into one reused buffer with no SDK (<see cref="CannedExchange"/>), so it shows what the
/// harness allocates.
/// </remarks>
[MemoryDiagnoser]
public class BlobContentBenchmarks : IDisposable
{
    private const string BlobId = "blob_bench000000000000000001";
    private const string MediaType = "application/octet-stream";
    private const int MiB = 1024 * 1024;

    private static readonly OpenCodeClientOptions Options = new()
    {
        Endpoint = new Uri("https://benchmark.invalid"),
        Password = "benchmark",
    };

    private CannedExchange? _raw;
    private CannedResponseHandler? _handler;
    private HttpClient? _httpClient;
    private OpenCodeClient? _client;

    public static IEnumerable<WireFixture> Fixtures()
    {
        yield return Blob("blob-1m", MiB);
        yield return Blob("blob-16m", 16 * MiB);
    }

    [ParamsSource(nameof(Fixtures))]
    public WireFixture Fixture { get; set; } = null!;

    /// <summary>Proves the operation returns exactly the file's bytes and the raw row drains all of them.</summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        _handler = new CannedResponseHandler(Fixture.Bytes, MediaType);
        _httpClient = new HttpClient(_handler);
        _client = new OpenCodeClient(_httpClient, Options);
        _raw = new CannedExchange(_httpClient, HttpMethod.Get, Options.Endpoint!);
        await _raw.RequireDrainAsync(Fixture.WireBytes).ConfigureAwait(false);

        var response = await OldGetBlobContentAsync().ConfigureAwait(false);
        if (!response.Content.Span.SequenceEqual(Fixture.Bytes) || !string.Equals(response.ContentType, MediaType, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The download did not return exactly the file's bytes and media type.");
        }
    }

    /// <summary>The complete generated operation: send, buffer the body, copy it into the caller's array.</summary>
        [Benchmark]
    public int GetBlobContentAsync() => StringProbe.Run(7);

    private Task<ExperimentalBlobContentResponse> OldGetBlobContentAsync() => _client!.Experimental.GetBlobContentAsync(BlobId);

    /// <summary>The harness floor: a bare send through the same handler with the body drained, no SDK.</summary>
    [Benchmark]
    public Task<int> SendRawRequestAsync() => _raw!.SendAndDrainAsync();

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
            _httpClient?.Dispose();
            _handler?.Dispose();
        }
    }

    /// <summary>A file of every byte value, so most of it is not valid UTF-8 text.</summary>
    private static WireFixture Blob(string name, int length) =>
        new(name, [.. Enumerable.Range(0, length).Select(static index => (byte)(index & 0xFF))], items: 1, payloadBytesPerItem: length);
}
