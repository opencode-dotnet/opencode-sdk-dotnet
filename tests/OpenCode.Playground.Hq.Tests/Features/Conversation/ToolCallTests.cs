using System.Text.Json;
using System.Xml.Linq;
using OpenCode.Playground.Hq.Tests.Features.Conversation.Support;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;
using static OpenCode.Playground.Hq.Tests.Features.Conversation.Support.ConversationScenario;

namespace OpenCode.Playground.Hq.Tests.Features.Conversation;

public sealed class ToolCallTests
{
    private static readonly Dictionary<string, JsonElement> Input = Json("""{"command":"dotnet build","timeout":5,"quiet":true,"env":{"CI":"1"}}""");
    private static readonly SessionStructuredError Error = new() { Type = "tool.failed", Message = "exit <1>" };

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_A_Finished_Call_In_Its_Place(bool stored)
    {
        // The call can arrive again, because HQ subscribes before it reads history.
        var html = await RenderAsync(stored, new SessionMessageToolStateCompleted { Input = Input, Content = [] }, [Asked(), Called(), Done(), Delta(1, "after"), Asked(), Called()]);

        var parts = html.Split("<div class=\"tool\">");
        await Assert.That(parts.Length).IsEqualTo(2);
        await Assert.That(parts[0]).Contains("before");
        await Assert.That(parts[1]).Contains("&#x2713; shell<span class=\"meta\"> [command=dotnet build, timeout=5, quiet=true]</span>").And.Contains("after");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_The_Error_Of_A_Failed_Call(bool stored)
    {
        var html = await RenderAsync(stored, new SessionMessageToolStateError { Input = Input, Error = Error }, [Asked(), Called(), Broken()]);

        await Assert.That(html).Contains("&#x2717; shell").And.Contains("<p class=\"turn-error\">exit &lt;1&gt;</p>");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_The_Calls_Of_A_Script_In_The_Servers_Order(bool stored)
    {
        var metadata = Json("""
            {"toolCalls":[{"tool":"read","status":"error","input":{"path":"gone"}},{"tool":"shell","status":"running","input":{"command":"ls"}},
             {"tool":"edit","status":"completed"},{"tool":"grep","status":"interrupted"},{"tool":"stateless"},{"tool":"later","status":"queued"},{"status":"completed"},7]}
            """);
        var html = await RenderAsync(stored, new SessionMessageToolStateRunning { Input = Json("""{"code":"await tools.read()"}"""), Metadata = metadata },
            [Asked("execute"), Called(), new SessionToolProgress { Id = "evt_5", Created = 7, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Id = "call", Metadata = metadata } }], "execute");

        await Assert.That(Rows(html)).IsEquivalentTo(["Running: execute", "✗ read [path=gone]", "Running: shell [command=ls]", "✓ edit", "– grep"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_A_Broken_Script_As_Failed(bool stored)
    {
        // The server completes such a call; only its metadata says that the script broke.
        var metadata = Json("""{"error":true,"toolCalls":[{"tool":"read","status":"completed"}]}""");
        IToolContent[] content = [new ToolTextContent { Text = "x is not defined" }];
        var html = await RenderAsync(stored, new SessionMessageToolStateCompleted { Input = Input, Content = content, Metadata = metadata },
            [Asked("execute"), Done() with { Data = Done().Data with { Metadata = metadata, Content = content } }], "execute");

        await Assert.That(Rows(html)).IsEquivalentTo(["✗ execute", "✓ read"], CollectionOrdering.Matching);
        await Assert.That(html).Contains("<p class=\"turn-error\">x is not defined</p>");
    }

    /// <summary>The first line of each tool row, as a reader hears it.</summary>
    private static IEnumerable<string> Rows(string html) => html.Split("<div class=\"tool\">").Skip(1)
        .Select(static row => XElement.Parse(row[..(row.IndexOf("</p>", StringComparison.Ordinal) + 4)]).Value.Trim());

    private static Dictionary<string, JsonElement> Json(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static async Task<string> RenderAsync(bool stored, ISessionMessageToolState state, IEvent[] live, string name = "shell")
    {
        var tool = Tool() with { Id = "call", Name = name, State = state };
        using var scenario = new ConversationScenario().WithHistory(User(), stored ? Assistant(Text("before"), tool, Text("after")) : Assistant(Text("before")));
        await scenario.FollowAsync(stored ? [Asked(name), Called()] : live);
        return await CompactionTests.RenderAsync(scenario);
    }

    private static SessionToolInputStarted Asked(string name = "shell") =>
        new() { Id = "evt_1", Created = 5, Durable = new() { AggregateId = SessionId, Seq = 5, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Id = "call", Name = name } };
    private static SessionToolCalled Called() =>
        new() { Id = "evt_2", Created = 6, Durable = new() { AggregateId = SessionId, Seq = 6, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Id = "call", Input = Input, Executed = false } };
    private static SessionToolSuccess Done() =>
        new() { Id = "evt_3", Created = 7, Durable = new() { AggregateId = SessionId, Seq = 7, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Id = "call", Content = [], Executed = false } };
    private static SessionToolFailed Broken() =>
        new() { Id = "evt_4", Created = 7, Durable = new() { AggregateId = SessionId, Seq = 7, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Id = "call", Error = Error, Executed = false } };
}
