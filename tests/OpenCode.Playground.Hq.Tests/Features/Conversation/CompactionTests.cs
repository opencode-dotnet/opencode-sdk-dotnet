using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenCode.Playground.Hq.Features.Conversation;
using OpenCode.Playground.Hq.Features.Panel;
using OpenCode.Playground.Hq.Features.Sessions;
using OpenCode.Playground.Hq.Features.Terminal;
using OpenCode.Playground.Hq.Tests.Features.Conversation.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;
using static OpenCode.Playground.Hq.Tests.Features.Conversation.Support.ConversationScenario;

namespace OpenCode.Playground.Hq.Tests.Features.Conversation;

public sealed class CompactionTests
{
    private const string Working = "</span>Working</p>";
    private const string Reason = "the model <refused>";
    private const string Queued = "<p class=\"compaction-divider\">Session compaction queued</p>";

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_A_Running_Compaction_In_Place_Of_Working(bool stored)
    {
        var html = await RenderAsync(stored, new SessionMessageCompactionRunning { Id = "msg_2", Summary = "half a summary", Reason = "manual", Time = new() { Created = 2 } },
            CompactionStarted("msg_2"), Enqueued("msg_4"));

        await Assert.That(html).Contains("<p class=\"compaction-divider\" role=\"status\">Compacting</p>");
        await Assert.That(html).DoesNotContain("half a summary").And.DoesNotContain(Working);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_A_Finished_Compaction_With_Its_Summary(bool stored)
    {
        var html = await RenderAsync(stored, StoredCompleted("msg_2"), CompactionStarted("msg_2"), CompactionEnded("evt_end"));

        await Assert.That(html).Contains("<details><summary class=\"compaction-divider\">Compacted</summary>");
        await Assert.That(html).Contains("<h3>Goal</h3>").And.Contains("<p class=\"compaction-usage\">12.3K in &#xB7; 7 out</p>");
        await Assert.That(html).Contains(Working).And.DoesNotContain("Compacting");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SessionScreen_Should_Show_A_Failed_Compaction_With_Its_Reason(bool stored)
    {
        var html = await RenderAsync(stored, StoredFailed("msg_2"), CompactionStarted("msg_2"), CompactionFailed("evt_fail", "msg_2"));

        await Assert.That(html).Contains("<p class=\"compaction-divider\">Session compaction failed &#xB7; 12.3K in &#xB7; 7 out</p>");
        await Assert.That(html).Contains("<p class=\"compaction-error\">the model &lt;refused&gt;</p>");
        await Assert.That(html).Contains(Working).And.DoesNotContain("Compacting");
    }

    [Test]
    [Arguments("aborted", "Session compaction cancelled")]
    [Arguments("compaction.interrupted", "Session compaction interrupted")]
    public async Task SessionScreen_Should_Name_A_Stopped_Compaction_Without_An_Error(string type, string label)
    {
        var html = await RenderAsync(stored: true, StoredFailed("msg_2") with { Tokens = null, Error = new() { Type = type, Message = Reason } });

        await Assert.That(html).Contains($"<p class=\"compaction-divider\">{label}</p>");
        await Assert.That(html).DoesNotContain("compaction-error");
    }

    [Test]
    public async Task SessionScreen_Should_Show_Working_Again_For_The_Prompt_After_An_Unfinished_Compaction()
    {
        var html = await RenderAsync(stored: false, StoredCompleted("msg_2"), CompactionStarted("msg_2"), Enqueued("msg_4"), WaitingMessageTests.Delivered("msg_4"));

        await Assert.That(html).Contains("Compacting").And.Contains(Working);
    }

    [Test]
    public async Task FollowAsync_Should_Settle_The_Running_Row_Where_It_Stands()
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        await scenario.FollowAsync(CompactionStarted("msg_2"), Enqueued("msg_4"), CompactionEnded("evt_end"));

        await Assert.That(Rows(scenario)).IsEquivalentTo(["you", "msg_2 Completed", "you"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FollowAsync_Should_Not_Repeat_A_Compaction_That_History_Already_Holds()
    {
        // HQ subscribes before it reads history, so an end can arrive after its stored copy. It names no start.
        using var scenario = new ConversationScenario().WithHistory(User(), StoredCompleted("msg_2"));
        await scenario.FollowAsync(CompactionStarted("msg_2"), CompactionEnded("evt_end"), CompactionFailed("evt_3", null), CompactionFailed("evt_3", null));

        await Assert.That(Rows(scenario)).IsEquivalentTo(["you", "msg_2 Completed", "msg_3 Failed"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task SessionScreen_Should_Show_A_Compaction_As_Queued_From_The_Press_Until_The_Server_Lists_None()
    {
        using var scenario = new ConversationScenario().WithHistory(User());
        await scenario.FollowAsync(Started());
        var release = scenario.MessageCalls.CompactRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = scenario.Conversation.CompactAsync(null);
        await Assert.That(await RenderAsync(scenario)).Contains(Queued).And.Contains(Working);

        await scenario.FollowAsync();
        await Assert.That(scenario.Conversation.CompactionQueued).IsTrue().Because("the server's list can be older than the press");

        release.SetResult();
        await request;
        await Assert.That(scenario.Conversation.CompactionQueued).IsTrue();

        await scenario.FollowAsync();
        await Assert.That(scenario.Conversation.CompactionQueued).IsFalse();
    }

    [Test]
    public async Task CompactAsync_Should_Keep_The_Row_Of_The_Compaction_That_Already_Waits()
    {
        using var scenario = new ConversationScenario();
        scenario.MessageCalls.Inbox = [WaitingCompaction("msg_first")];
        await scenario.FollowAsync();
        var opened = scenario.Conversation.CompactionQueued;
        scenario.MessageCalls.ToolFailure = new OpenCodeTransportException(Reason);
        await scenario.Conversation.CompactAsync(null);

        await Assert.That(opened).IsTrue();
        await Assert.That(scenario.Conversation.CompactionQueued).IsTrue();
    }

    [Test]
    public async Task CompactAsync_Should_Not_Touch_The_Session_Opened_Meanwhile()
    {
        using var scenario = new ConversationScenario();
        await scenario.FollowAsync();
        var release = scenario.MessageCalls.CompactRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.MessageCalls.ToolFailure = new OpenCodeTransportException(Reason);
        var request = scenario.Conversation.CompactAsync(null);
        await scenario.Conversation.FollowAsync("ses_next", CancellationToken.None);
        release.SetResult();
        await request;

        await Assert.That(scenario.Conversation.CompactionQueued).IsFalse();
        await Assert.That(scenario.Conversation.LastError).IsNull();
    }

    [Test]
    public async Task CompactAsync_Should_Not_Bring_Back_A_Row_When_The_Answer_Is_Late()
    {
        using var scenario = new ConversationScenario();
        await scenario.FollowAsync(CompactionStarted("msg_first"));
        scenario.MessageCalls.Inbox = [WaitingCompaction("msg_first")];
        await scenario.Conversation.CompactAsync(null);

        await Assert.That(scenario.Conversation.CompactionQueued).IsFalse();
    }

    [Test]
    [Arguments("started")]
    [Arguments("failed")]
    [Arguments("delivered")]
    [Arguments("cancelled")]
    public async Task FollowAsync_Should_End_The_Wait_With_The_Servers_Event(string ending)
    {
        using var scenario = new ConversationScenario();
        var waited = false;
        scenario.EventCalls.Items = [Connected, () => CompactionEnqueued("msg_2"), () =>
        {
            waited = scenario.Conversation.CompactionQueued;
            return ending switch
            {
                "started" => CompactionStarted("msg_2"),
                "failed" => CompactionFailed("evt_fail", "msg_2"),
                "delivered" => new SessionInboxDelivered { Id = "evt_delivered", Created = 7, Durable = new() { AggregateId = SessionId, Seq = 7, Version = 1 }, Data = new() { SessionId = SessionId, InboxId = "msg_2" } },
                _ => Cancelled("msg_2"),
            };
        }];
        await scenario.Conversation.FollowAsync(SessionId, CancellationToken.None);

        await Assert.That(waited).IsTrue();
        await Assert.That(scenario.Conversation.CompactionQueued).IsFalse();
    }

    private static SessionInboxEnqueued CompactionEnqueued(string id)
    {
        var enqueued = Enqueued(id);
        return enqueued with { Data = enqueued.Data with { Item = new SessionInboxItemCompaction { Payload = WaitingCompaction(id).Payload, Delivery = SessionInboxDelivery.Steer } } };
    }

    private static IEnumerable<string> Rows(ConversationScenario scenario) =>
        scenario.Conversation.Lines.Select(static line => line.Compaction is { } marker ? $"{marker.Id} {marker.State}" : line.Author);

    /// <summary>The session page during a turn, with the compaction read from history or followed live.</summary>
    private static async Task<string> RenderAsync(bool stored, ISessionMessageInfo message, params IEvent[] live)
    {
        using var scenario = new ConversationScenario();
        _ = stored ? scenario.WithHistory(User(), message) : scenario.WithHistory(User());
        await scenario.FollowAsync(stored ? [Started()] : [Started(), .. live]);
        return await RenderAsync(scenario);
    }

    internal static async Task<string> RenderAsync(ConversationScenario scenario)
    {
        var services = WebApplication.CreateBuilder().Services.AddSingleton<OpenCodeClient>(scenario).AddSingleton(scenario.Conversation)
            .AddSingleton<SessionBoard>().AddSingleton<SessionTerminal>().AddSingleton<PromptDraft>().AddSingleton<PanelState>().AddSingleton<SourceSnippets>();
        _ = services.AddRazorComponents();
        await using var provider = services.BuildServiceProvider();
        var origin = new UriBuilder().Uri;
        ((IHostEnvironmentNavigationManager)provider.GetRequiredService<NavigationManager>())
            .Initialize(origin.AbsoluteUri, new Uri(origin, $"sessions/{SessionId}").AbsoluteUri);
        provider.GetRequiredService<SessionBoard>().Remember(scenario.MessageCalls.Info);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SessionScreen>(ParameterView.FromDictionary(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [nameof(SessionScreen.SessionId)] = SessionId }))).ToHtmlString());
    }

    private static TokenUsageInfo Usage() => new() { Input = 12_000, Output = 3, Reasoning = 4, Cache = new() { Read = 340, Write = 5 } };

    private static SessionStructuredError Refused() => new() { Type = "compaction.failed", Message = Reason };

    private static SessionMessageCompactionCompleted StoredCompleted(string id) =>
        new() { Id = id, Summary = "### Goal", Reason = "manual", Time = new() { Created = 2 }, Tokens = Usage() };

    private static SessionMessageCompactionFailed StoredFailed(string id) =>
        new() { Id = id, Reason = "manual", Time = new() { Created = 2 }, Tokens = Usage(), Error = Refused() };

    private static SessionCompactionStarted CompactionStarted(string inputId) => new()
    {
        Id = "evt_start",
        Created = 6,
        Durable = new() { AggregateId = SessionId, Seq = 6, Version = 1 },
        Data = new() { SessionId = SessionId, InputId = inputId, Reason = "manual" },
    };

    private static SessionCompactionEnded CompactionEnded(string id) => new()
    {
        Id = id,
        Created = 8,
        Durable = new() { AggregateId = SessionId, Seq = 8, Version = 1 },
        Data = new() { SessionId = SessionId, Reason = "manual", Text = "### Goal", Tokens = Usage() },
    };

    private static SessionCompactionFailed CompactionFailed(string id, string? inputId) => new()
    {
        Id = id,
        Created = 9,
        Durable = new() { AggregateId = SessionId, Seq = 9, Version = 1 },
        Data = new() { SessionId = SessionId, InputId = inputId, Reason = "manual", Tokens = Usage(), Error = Refused() },
    };
}
