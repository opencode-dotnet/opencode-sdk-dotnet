using System.Text;
using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Tests.Serialization;

/// <summary>Holds an answer read from its bytes to the same answer read through the envelope's metadata, which text still takes.</summary>
public sealed class EnvelopePayloadReaderTests
{
    private const string Session = """
        {"id":"ses_1","projectID":"prj_1","title":"one","cost":0,"tokens":{"input":1,"output":2,"reasoning":0,"cache":{"read":0,"write":0}},"time":{"created":1,"updated":2},"location":{"directory":"/repo"}}
        """;

    private const string Active = """{"ses_1":{"type":"running"},"ses_2":{"type":"running"}}""";

    private const string Inbox = """
        [{"id":"msg_1","sessionID":"ses_1","time":{"created":1},"type":"user","payload":{"text":"go on"},"delivery":"steer"},{"type":"not-yet-known","id":"msg_2"}]
        """;

    private const string Jobs = """
        [{"kind":"shell","id":"job_1","sessionID":"ses_1","status":"running","time":{"started":1},"progress":{"message":"half"},"shellID":"sh_1","command":"dotnet test"},{"kind":"not-yet-known"}]
        """;

    private const string Info = """{"urls":["http://localhost:4096"],"version":"1.0.0","pid":42,"paths":{"tmp":"/tmp/opencode"},"new":[1]}""";

    private static readonly string[] PayloadMark = ["PAYLOAD"];

    private static readonly string[] Answers = ["session", "active", "inbox", "jobs"];

    private static readonly string[] ReadBodies =
    [
        """{"data":PAYLOAD}""",
        " \n{ \"data\" : PAYLOAD } \n",
        """{"new":{"data":[1,{"data":null}]},"data":PAYLOAD,"other":"text"}""",
        """{"data":PAYLOAD,"data":PAYLOAD}""",
        """{"\u0064ata":PAYLOAD}""",
    ];

    private static readonly string[] RefusedBodies =
    [
        """{"data":null}""",
        """{"data":null,"data":PAYLOAD}""",
        """{"data":PAYLOAD,"data":null}""",
        """{"data":{"id":1},"data":PAYLOAD}""",
        """{"data":7}""",
        """{"data":"text"}""",
        """{"data":[null,3]}""",
        """{"Data":PAYLOAD}""",
        "{}",
        "[PAYLOAD]",
        "null",
        "",
        """{"data":PAYLOAD""",
        """{"data":PAYLOAD,}""",
        """{"data":PAYLOAD}x""",
        """{"data":PAYLOAD}{}""",
        """/**/{"data":PAYLOAD}""",
        """{"data":PAYLOAD,"other":[1,}""",
        """{"\ud800, half of a character in a name that the SDK does not know":1,"data":PAYLOAD}""",
    ];

    public static IEnumerable<(string Answer, string Body, bool Read)> Rows() =>
        from answer in Answers
        from row in ReadBodies.Select(static body => (Body: body, Read: true)).Concat(RefusedBodies.Select(static body => (Body: body, Read: false)))
        select (answer, row.Body, row.Read);

    [Test]
    [MethodDataSource(nameof(Rows))]
    public async Task An_Answer_Should_Read_As_Through_Its_Envelope(string answer, string body, bool read)
    {
        ArgumentNullException.ThrowIfNull(body);
        var (fromBytes, fromText, payload) = answer switch
        {
            "session" => Observe<SessionResponse, SessionInfo>(SessionResponseAdapter.Instance, Fill(body, Session),
                static response => JsonSerializer.Serialize(response.Session, OpenCodeJsonContext.Default.SessionInfo)),
            "active" => Observe<SessionActiveResponse, IReadOnlyDictionary<string, SessionActive>>(SessionActiveResponseAdapter.Instance, Fill(body, Active),
                static response => string.Concat(response.Active.Select(static entry => entry.Key + entry.Value.Type))),
            "jobs" => Observe<ExperimentalJobListResponse, IReadOnlyList<IJobInfo>>(ExperimentalJobListResponseAdapter.Instance, Fill(body, Jobs),
                static response => string.Concat(response.Jobs.Select(static job => JsonSerializer.Serialize(job, OpenCodeJsonContext.Default.IJobInfo)))),
            _ => Observe<SessionInboxListResponse, IReadOnlyList<ISessionInboxInfo>>(SessionInboxListResponseAdapter.Instance, Fill(body, Inbox),
                static response => string.Concat(response.Inbox.Select(static item => JsonSerializer.Serialize(item, OpenCodeJsonContext.Default.ISessionInboxInfo)))),
        };

        await Assert.That(fromBytes).IsEqualTo(fromText);
        await Assert.That(payload is not null).IsEqualTo(read);
        await Assert.That(fromBytes.StartsWith(nameof(OpenCodeTransportException), StringComparison.Ordinal)).IsEqualTo(!read);
    }

    [Test]
    [Arguments(Info, true)]
    [Arguments(" \n" + Info + "\n ", true)]
    [Arguments("{}", false)]
    [Arguments("[" + Info + "]", false)]
    [Arguments("null", false)]
    [Arguments("", false)]
    [Arguments(Info + "x", false)]
    [Arguments(Info + "{}", false)]
    [Arguments(Info + " \"text\"", false)]
    [Arguments(Info + " 7", false)]
    [Arguments(Info + " null", false)]
    [Arguments("{\"pid\":null," + "\"new\":" + Info + "}", false)]
    public async Task An_Answer_Without_An_Envelope_Should_Read_As_Through_Its_Metadata(string body, bool read)
    {
        var (fromBytes, fromText, _) = Observe<ServerInfoResponse, ServerInfo>(ServerInfoResponseAdapter.Instance, body,
            static response => JsonSerializer.Serialize(response.ServerInfo, OpenCodeJsonContext.Default.ServerInfo));

        await Assert.That(fromBytes).IsEqualTo(fromText);
        await Assert.That(fromBytes.StartsWith(nameof(OpenCodeTransportException), StringComparison.Ordinal)).IsEqualTo(!read);
    }

    private static string Fill(string body, string payload) => string.Join(payload, body.Split(PayloadMark, StringSplitOptions.None));

    private static (string FromBytes, string FromText, object? Payload) Observe<TResponse, TPayload>(
        ResponseAdapter<TResponse> adapter, string body, Func<TResponse, string> print)
        where TResponse : OpenCodeResponse
        where TPayload : class
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        return (Outcome(() => print(adapter.AdaptSuccess(200, bytes))), Outcome(() => print(adapter.Adapt(200, body))),
            EnvelopePayloadReader.ReadOrNull<TPayload>(bytes, "data"u8));
    }

    private static string Outcome(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (OpenCodeTransportException exception)
        {
            var inner = exception.InnerException as JsonException;
            return $"{nameof(OpenCodeTransportException)}|{exception.Message}|{inner?.Message}|{inner?.Path}";
        }
    }
}
