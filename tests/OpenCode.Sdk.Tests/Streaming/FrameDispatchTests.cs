using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Streaming;

public sealed class FrameDispatchTests
{
    private const string FirstPayload = "{\"value\":\"first\"}";
    private const string DieCause = "[{\"tag\":\"Die\",\"detail\":\"boom\"}]";
    private const string MalformedData = "not json";

    [Test]
    public async Task ReadPayload_Should_Yield_The_Default_Frame_Payload()
    {
        var frame = TestFrames.FromText(ServerSentEvent.DefaultName, FirstPayload);

        var payload = FrameDispatch.ReadPayload(frame, new TestStreamAdapter());

        await Assert.That(payload.Value).IsEqualTo("first");
    }

    [Test]
    public async Task ReadPayload_Should_Throw_The_Typed_Failure_For_The_Declared_Failure_Frame()
    {
        var frame = TestFrames.FromText(TestStreamAdapter.StreamFailureEventName, DieCause);

        var exception = Assert.Throws<OpenCodeStreamFailureException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter()));

        var cause = (TestStreamFailureCause)exception.Causes.Single();
        await Assert.That(cause.Tag).IsEqualTo("Die");
        await Assert.That(cause.Detail).IsEqualTo("boom");
    }

    [Test]
    public async Task ReadPayload_Should_Refuse_A_Frame_Named_Outside_The_Contract()
    {
        var frame = TestFrames.FromText("surprise", FirstPayload);

        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter()));

        await Assert.That(exception).IsNotTypeOf<OpenCodeStreamFailureException>();
        await Assert.That(exception.Message).Contains("surprise");
    }

    [Test]
    public async Task ReadPayload_Should_Refuse_A_Malformed_Payload()
    {
        var frame = TestFrames.FromText(ServerSentEvent.DefaultName, MalformedData);

        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter(), new SharedStrings()));
        var leftOnThisThread = SharedStrings.Reading;

        await Assert.That(exception.InnerException).IsTypeOf<JsonException>();
        await Assert.That(leftOnThisThread).IsNull();
    }

    [Test]
    public async Task ReadPayload_Should_Refuse_A_Null_Payload()
    {
        var frame = TestFrames.FromText(ServerSentEvent.DefaultName, "null");

        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter()));

        await Assert.That(exception.Message).Contains("null");
    }

    [Test]
    public async Task ReadPayload_Should_Refuse_A_Malformed_Failure_Cause()
    {
        var frame = TestFrames.FromText(TestStreamAdapter.StreamFailureEventName, MalformedData);

        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter()));

        await Assert.That(exception).IsNotTypeOf<OpenCodeStreamFailureException>();
        await Assert.That(exception.InnerException).IsTypeOf<JsonException>();
    }

    [Test]
    public async Task ReadPayload_Should_Refuse_A_Null_Failure_Cause()
    {
        var frame = TestFrames.FromText(TestStreamAdapter.StreamFailureEventName, "null");

        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, new TestStreamAdapter()));

        await Assert.That(exception).IsNotTypeOf<OpenCodeStreamFailureException>();
        await Assert.That(exception.Message).Contains("null failure cause");
    }

    [Test]
    [MethodDataSource(nameof(EventRefusals))]
    [MethodDataSource(nameof(LogRefusals))]
    public async Task ReadPayload_Should_Keep_The_Failure_When_The_Unknown_Arm_Refuses(
        (string Name, string Body, Func<string, object> Read) row)
    {
        var exception = Assert.Throws<OpenCodeTransportException>(() => _ = row.Read(row.Body));

        await Assert.That(exception.Message).IsEqualTo("The opencode event stream produced a malformed frame payload.");
        await Assert.That(exception.InnerException).IsTypeOf<JsonException>();
    }

    public static IEnumerable<(string Name, string Body, Func<string, object> Read)> EventRefusals() => Refusals(static body => FrameDispatch.ReadPayload(
        TestFrames.FromText(ServerSentEvent.DefaultName, body), EventSubscribeResponseStreamAdapter.Instance));

    public static IEnumerable<(string Name, string Body, Func<string, object> Read)> LogRefusals() => Refusals(static body => FrameDispatch.ReadPayload(
        TestFrames.FromText(ServerSentEvent.DefaultName, body), ExperimentalSessionLogResponseStreamAdapter.Instance));

    private static IEnumerable<(string Name, string Body, Func<string, object> Read)> Refusals(Func<string, object> read) =>
    [
        ("invalid JSON", MalformedData, read),
        ("array", new JsonArray().ToJsonString(), read),
        ("missing type", new JsonObject().ToJsonString(), read),
        ("numeric type", new JsonObject { ["type"] = 42 }.ToJsonString(), read),
        ("empty type", new JsonObject { ["type"] = "" }.ToJsonString(), read),
        ("whitespace type", new JsonObject { ["type"] = "  " }.ToJsonString(), read),
    ];

    [Test]
    public async Task ReadPayload_Should_Keep_The_Primary_Failure_For_An_Unreadable_Rpc_Event()
    {
        var body = new FixtureLoader().LoadJson("Events.session-created.json");
        var frame = TestFrames.FromText(ServerSentEvent.DefaultName, WireBodyData.EventWithoutData("rpc.foo", body));
        var exception = Assert.Throws<OpenCodeTransportException>(
            () => _ = FrameDispatch.ReadPayload(frame, EventSubscribeResponseStreamAdapter.Instance));

        await Assert.That(exception.Message).IsEqualTo("The opencode event stream produced a malformed frame payload.");
        await Assert.That(exception.InnerException).IsTypeOf<JsonException>();
        await Assert.That(exception.InnerException!.Message)
            .IsEqualTo("JSON deserialization for type 'OpenCode.Sdk.Models.EventRpc' was missing required properties including: 'data'.");
    }
}
