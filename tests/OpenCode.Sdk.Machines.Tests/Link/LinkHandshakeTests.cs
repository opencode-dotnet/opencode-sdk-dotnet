using System.Text;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Tests.Link.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Machines.Tests.Link;

public sealed class LinkHandshakeTests
{
    [Test]
    public async Task Handshake_And_Frames_Should_Have_The_Bytes_OpenCode_Recorded()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("home_identity"));

        await Assert.That(handshake.Start()).IsEquivalentTo(recorded.Output("message_1"), CollectionOrdering.Matching);
        var third = handshake.Answer(new ArraySegment<byte>(recorded.Output("message_2")));
        await Assert.That(third).IsEquivalentTo(recorded.Output("message_3"), CollectionOrdering.Matching);

        using var session = handshake.Complete(new ArraySegment<byte>(recorded.Output("welcome")));
        await Assert.That(session.MachineName).IsEqualTo(recorded.InputText("machine"));

        var writer = new LinkFrameWriter(session);
        foreach (var message in new[] { "hello", "to_home" })
        {
            var frame = writer.Write(new ArraySegment<byte>(Encoding.UTF8.GetBytes(recorded.InputText(message))), offset: 0);
            await Assert.That(frame).IsEquivalentTo(recorded.Output(message), CollectionOrdering.Matching);
        }

        var received = new LinkFrameReader(session).Read(new ArraySegment<byte>(recorded.Output("to_worker")));
        await Assert.That(Encoding.UTF8.GetString([.. received!.Value])).IsEqualTo(recorded.InputText("to_worker"));
    }

    /// <summary>The third message carries the join secret, so it must not exist for a server that proved nothing.</summary>
    [Test]
    public async Task Answer_Should_Refuse_A_Server_That_Claims_The_Key_But_Signs_With_Another()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("home_identity"));
        _ = handshake.Start();

        var unproven = await RecordedLink.LoadComputedAsync("unproven_message_2");
        _ = await Assert.That(() => handshake.Answer(new ArraySegment<byte>(unproven))).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Answer_Should_Refuse_A_Server_With_Another_Key()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("worker_identity"));
        _ = handshake.Start();

        _ = await Assert.That(() => handshake.Answer(new ArraySegment<byte>(recorded.Output("message_2")))).Throws<OpenCodeTransportException>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(40)]
    [Arguments(191)]
    public async Task Answer_Should_Refuse_A_Changed_Message(int position)
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("home_identity"));
        _ = handshake.Start();
        var changed = recorded.Output("message_2");
        changed[position] ^= 1;

        _ = await Assert.That(() => handshake.Answer(new ArraySegment<byte>(changed))).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Answer_Should_Refuse_A_Short_Message()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("home_identity"));
        _ = handshake.Start();

        _ = await Assert.That(() => handshake.Answer(new ArraySegment<byte>(recorded.Output("message_2"), 0, 31))).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Answer_Should_Send_Zeros_Instead_Of_A_Secret_Once_Paired()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = recorded.CreateHandshake(recorded.Output("home_identity"), paired: true);
        _ = handshake.Start();

        var third = handshake.Answer(new ArraySegment<byte>(recorded.Output("message_2")));

        await Assert.That(third).IsEquivalentTo(await RecordedLink.LoadComputedAsync("message_3_without_secret"), CollectionOrdering.Matching);
    }

    /// <summary>A second session would start with the same keys and counters as the first.</summary>
    [Test]
    public async Task Complete_Should_Give_The_Keys_Once()
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = CreateAnswered(recorded);
        var welcome = new ArraySegment<byte>(recorded.Output("welcome"));
        using var session = handshake.Complete(welcome);

        _ = await Assert.That(() => handshake.Complete(welcome)).Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("welcome_local")]
    [Arguments("welcome_capital")]
    public async Task Complete_Should_Refuse_A_Name_No_Machine_Can_Have(string welcome)
    {
        using var recorded = await RecordedLink.LoadAsync();
        using var handshake = CreateAnswered(recorded);
        var message = await RecordedLink.LoadComputedAsync(welcome);

        _ = await Assert.That(() => handshake.Complete(new ArraySegment<byte>(message))).Throws<OpenCodeTransportException>();
    }

    private static LinkHandshake CreateAnswered(RecordedLink recorded)
    {
        var handshake = recorded.CreateHandshake(recorded.Output("home_identity"));
        _ = handshake.Start();
        _ = handshake.Answer(new ArraySegment<byte>(recorded.Output("message_2")));
        return handshake;
    }
}
