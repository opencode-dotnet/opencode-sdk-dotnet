using System.Text;
using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// The small answers that a waiting program asks for again and again: a session, its inbox and the
/// jobs, one item each, through the complete generated operation. The server info and the active
/// sessions have rungs of their own (<see cref="InfoBenchmarks"/>, <see cref="SessionActiveBenchmarks"/>).
/// </summary>
[MemoryDiagnoser]
public class SmallAnswerBenchmarks
{
    private const string InboxBody = """
        [{"id":"msg_bench","sessionID":"ses_bench0000000000000000001","time":{"created":1755100000},"type":"user","payload":{"text":"go on"},"delivery":"steer"}]
        """;

    private const string JobsBody = """
        [{"kind":"shell","id":"job_bench","sessionID":"ses_bench0000000000000000001","status":"running","title":"Run the tests","time":{"started":1755100000},"shellID":"sh_bench","command":"dotnet test","persistent":false}]
        """;

    private EventBenchmarkConnection? _connection;

    public static IEnumerable<WireFixture> Fixtures()
    {
        yield return Answer("session", BenchmarkFixtures.SessionInfoBody());
        yield return Answer("inbox-1", Encoding.UTF8.GetBytes(InboxBody));
        yield return Answer("jobs-1", Encoding.UTF8.GetBytes(JobsBody));
    }

    [ParamsSource(nameof(Fixtures))]
    public WireFixture Fixture { get; set; } = null!;

    [GlobalSetup]
    public async Task ConnectAsync()
    {
        _connection = Connect(Fixture.Bytes);
        var answer = await GetAsync().ConfigureAwait(false);
        if (answer is not (SessionResponse { Session.Title: "Fix the build" }
            or SessionInboxListResponse { Inbox: [Models.SessionInboxUser] }
            or ExperimentalJobListResponse { Jobs: [Models.JobShell] }))
        {
            throw new InvalidOperationException("The small-answer fixture did not materialize the expected answer.");
        }
    }

    /// <summary>The complete generated operation.</summary>
    [Benchmark]
    public async Task<OpenCodeResponse> GetAsync() => Fixture.Name switch
    {
        "session" => await _connection!.Client.Sessions.GetSessionClient("ses_bench").GetAsync().ConfigureAwait(false),
        "inbox-1" => await _connection!.Client.Sessions.GetSessionClient("ses_bench").ListInboxAsync().ConfigureAwait(false),
        _ => await _connection!.Client.Experimental.ListJobsAsync().ConfigureAwait(false),
    };

    [GlobalCleanup]
    public void Disconnect() => _connection?.Dispose();

    private static EventBenchmarkConnection Connect(byte[] body) => new(body,
        new OpenCodeClientOptions { Endpoint = new Uri("https://benchmark.invalid"), Password = "benchmark" },
        suspendingChunkBytes: null, "application/json");

    private static WireFixture Answer(string name, byte[] payload) =>
        new(name, BenchmarkFixtures.DataEnvelope(payload), items: 1, payloadBytesPerItem: payload.Length);
}
