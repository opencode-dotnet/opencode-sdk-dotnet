using OpenCode.Playground.Hq.Tests.Features.Conversation.Support;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;
using static OpenCode.Playground.Hq.Tests.Features.Conversation.Support.ConversationScenario;

namespace OpenCode.Playground.Hq.Tests.Features.Conversation;

public sealed class WaitingMessageTests
{
    private const string Waiting = "during the turn<p class=\"meta\">Waiting for the agent</p></div>";

    [Test]
    public async Task SessionScreen_Should_Show_A_Message_Of_A_Running_Turn_Apart_Until_The_Agent_Takes_It()
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        await scenario.FollowAsync(Started());
        _ = await scenario.Conversation.SendAsync("during the turn", CancellationToken.None);
        var id = scenario.MessageCalls.Prompt!.Id.Value!;
        var html = await CompactionTests.RenderAsync(scenario);
        await Assert.That(html[html.IndexOf("Working", StringComparison.Ordinal)..]).Contains(Waiting).And.Contains("Stop</button><button type=\"submit\"");
        await scenario.FollowAsync(Delta(0, "still the old step"), Delivered(id), Delta(1, "the answer"));
        await Assert.That(Texts(scenario)).IsEquivalentTo(["question", "still the old step", "during the turn", "the answer"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task SessionScreen_Should_Show_What_The_Server_Holds_And_Order_It_As_The_Agent_Takes_It()
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        scenario.MessageCalls.Inbox = [Inbox("msg_1", "question"), Inbox("msg_9", "during the turn")];
        await scenario.FollowAsync();
        await Assert.That(await CompactionTests.RenderAsync(scenario)).Contains(Waiting);

        await scenario.FollowAsync(Enqueued("msg_next"), Delivered("msg_9"), Delivered("msg_next"), Delivered("msg_1"));
        await Assert.That(Texts(scenario)).IsEquivalentTo(["question", "during the turn", "prompt"], CollectionOrdering.Matching);
    }

    internal static SessionInboxDelivered Delivered(string id) =>
        new() { Id = "evt_delivered", Created = 7, Durable = new() { AggregateId = SessionId, Seq = 7, Version = 1 }, Data = new() { SessionId = SessionId, InboxId = id } };
    private static SessionInboxUser Inbox(string id, string text) =>
        new() { Id = id, SessionId = SessionId, Time = new() { Created = 1 }, Payload = new() { Text = text }, Delivery = SessionInboxDelivery.Steer };
    private static IEnumerable<string> Texts(ConversationScenario scenario) => scenario.Conversation.Lines.Select(static line => line.Text);
}
