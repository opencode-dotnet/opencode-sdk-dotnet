using OpenCode.Playground.Hq.Tests.Features.Conversation.Support;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;
using static OpenCode.Playground.Hq.Tests.Features.Conversation.CompactionTests;
using static OpenCode.Playground.Hq.Tests.Features.Conversation.Support.ConversationScenario;

namespace OpenCode.Playground.Hq.Tests.Features.Conversation;

public sealed class TurnFailureTests
{
    private const string Row = "<p class=\"turn-error\"><span class=\"sr\">Error: </span>";
    private static readonly SessionStructuredError Error = Failed().Data.Error;

    [Test]
    [Arguments("the step's own reason")]
    [Arguments(null)]
    public async Task SessionScreen_Should_Keep_The_Reason_Of_A_Failed_Turn_From_History(string? step)
    {
        using var scenario = new ConversationScenario();
        var idle = new SessionMessageIdle { Id = "msg_4", Time = new() { Created = 4 }, Outcome = SessionMessageIdleOutcome.Failed, Error = Error };
        _ = step is null ? scenario.WithHistory(User(), idle) : scenario.WithHistory(User(), Assistant() with { Error = Error with { Message = step } }, idle);
        // The failure can arrive again, because HQ subscribes before it reads history.
        IEvent[] again = step is null ? [Failed() with { Id = "evt_4" }] : [StepFailed(Error), Failed() with { Id = "evt_4" }];
        foreach (var replay in new IEvent[][] { [], again })
        {
            await scenario.FollowAsync(replay);
            await Assert.That(scenario.Conversation.Lines.Skip(1).Select(static line => line.Text)).IsEquivalentTo([step ?? ErrorMessage], CollectionOrdering.Matching);
            await Assert.That(await RenderAsync(scenario)).Contains(Row);
        }
    }

    [Test]
    [Arguments("provider.free-limit", 1)]
    [Arguments("aborted", 0)]
    [Arguments("step.interrupted", 0)]
    public async Task SessionScreen_Should_Show_A_Live_Failure_Once_And_An_Interruption_Never(string type, int rows)
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        var ended = Failed();
        var error = Error with { Type = type };
        await scenario.FollowAsync(StepFailed(error), ended with { Data = ended.Data with { Error = error } });

        await Assert.That((await RenderAsync(scenario)).Split(Row).Length - 1).IsEqualTo(rows);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SessionScreen_Should_Say_Why_The_Server_Tries_Again_Until_The_Next_Step(bool stored)
    {
        using var scenario = new ConversationScenario();
        scenario.SessionCalls.Running = true;
        _ = scenario.WithHistory(User(), Assistant() with { Retry = stored ? new() { Attempt = 4, At = 9, Error = Error } : null });
        var retry = new SessionRetryScheduled { Id = "evt_retry", Created = 5, Durable = new() { AggregateId = SessionId, Seq = 5, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Attempt = 4, At = 9, Error = Error } };
        await scenario.FollowAsync(stored ? [] : [retry]);
        await Assert.That(await RenderAsync(scenario)).Contains($"</span>Attempt 4 - retrying</p><p class=\"meta\">{ErrorMessage}</p>");

        var model = new ModelRef { Id = "model", ProviderId = "provider" };
        await scenario.FollowAsync(new SessionStepStarted { Id = "evt_step", Created = 6, Durable = new() { AggregateId = SessionId, Seq = 5, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Agent = "build", Model = model, Started = 6 } });
        await Assert.That(await RenderAsync(scenario)).Contains("</span>Working</p>").And.DoesNotContain("retrying");
    }

    [Test]
    [Arguments(false, "The files that a turn changed show here when it ends.")]
    [Arguments(true, "Nothing changed in the last turn.")]
    public async Task SessionScreen_Should_Say_That_Nothing_Changed_Only_After_It_Asked(bool turnEnded, string text)
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        await scenario.FollowAsync(turnEnded ? [Started(), Succeeded()] : []);

        await Assert.That(await RenderAsync(scenario)).Contains($"<p class=\"meta\">{text}</p>");
    }

    private static SessionStepFailed StepFailed(SessionStructuredError error) =>
        new() { Id = "evt_failed", Created = 5, Durable = new() { AggregateId = SessionId, Seq = 5, Version = 1 }, Data = new() { SessionId = SessionId, AssistantMessageId = "msg_3", Error = error } };
}
