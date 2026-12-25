using System.Text.Json;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;

namespace OpenCode.Sdk.Tests.Serialization;

/// <summary>Holds the readers of what the inbox, the jobs and a fork contain to the metadata-only configuration, on every target.</summary>
public sealed class SmallAnswerReaderParityTests
{
    private static readonly string[] Changes = ["omit", "null", "wrong"];

    private static readonly Dictionary<string, (Type Union, string Json)> Items = new(StringComparer.Ordinal)
    {
        ["user"] = (typeof(ISessionInboxInfo), """
            {"id":"msg_1","sessionID":"ses_1","time":{"created":1.5},"type":"user","payload":{"text":"go on","agents":[{"name":"build","mention":{"start":1,"end":2,"text":"@build"}},null],"skills":[{"id":"s","name":"n","text":"t"}],"metadata":{"a":null}},"delivery":"steer"}
            """),
        ["synthetic"] = (typeof(ISessionInboxInfo), """{"id":"msg_1","sessionID":"ses_1","time":{"created":1},"type":"synthetic","payload":{"text":"note","description":"d"},"delivery":"queue"}"""),
        ["compaction"] = (typeof(ISessionInboxInfo), """{"id":"msg_1","sessionID":"ses_1","time":{"created":1},"type":"compaction","payload":{"any":1},"delivery":"steer"}"""),
        ["move"] = (typeof(ISessionInboxInfo), """{"id":"msg_1","sessionID":"ses_1","time":{"created":1},"type":"move","delivery":"steer","payload":{"projectID":"prj_1","subpath":"src","location":{"directory":"/repo"}}}"""),
        ["shell"] = (typeof(IJobInfo), """
            {"kind":"shell","id":"job_1","sessionID":"ses_1","status":"running","title":"tests","time":{"started":1,"completed":2},"progress":{"progress":0.5,"total":1,"message":"half","previews":["a","b"]},"shellID":"sh_1","command":"dotnet test","persistent":true}
            """),
        ["subagent"] = (typeof(IJobInfo), """{"kind":"subagent","id":"job_1","sessionID":"ses_1","status":"running","time":{"started":1},"childSessionID":"ses_2","agent":"build","description":"d"}"""),
        ["image"] = (typeof(IJobInfo), """{"kind":"image","id":"job_1","sessionID":"ses_1","status":"running","time":{"started":1},"path":"a.png","model":"m"}"""),
        ["video"] = (typeof(IJobInfo), """{"kind":"video","id":"job_1","sessionID":"ses_1","status":"running","time":{"started":1},"path":"a.mp4"}"""),
        ["codemode"] = (typeof(IJobInfo), """{"kind":"codemode","id":"job_1","sessionID":"ses_1","status":"running","time":{"started":1}}"""),
        ["before"] = (typeof(ISessionForkBoundary), """{"type":"before","messageID":"msg_1"}"""),
        ["through"] = (typeof(ISessionForkBoundary), """{"type":"through","messageID":"msg_1"}"""),
    };

    public static IEnumerable<string> Names() => Items.Keys;

    [Test]
    [MethodDataSource(nameof(Names))]
    public async Task Read_Should_Match_Metadata_For_Each_Member(string name)
    {
        var (union, json) = Items[name];
        using var document = JsonDocument.Parse(json);
        var bytes = ToolUnionCaseBuilder.Bytes(document.RootElement);
        await UnionReaderParityTests.CompareAsync(bytes, state: false, name, union);
        await UnionReaderParityTests.CompareAsync([.. "{\"new"u8, 0xFF, .. "\":[1],"u8, .. bytes.AsSpan(1)], state: false, name + "/a raw invalid byte in an unknown name", union);
        foreach (var member in document.RootElement.EnumerateObject())
        {
            foreach (var change in Changes)
            {
                await UnionReaderParityTests.CompareAsync(
                    await ToolUnionCaseBuilder.ChangeAsync(document.RootElement, member.Name, change), state: false, $"{name}/{member.Name}/{change}", union);
            }
        }
    }
}
