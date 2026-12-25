using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Extensions.Tests;

/// <summary>
/// An application's own JSON context over the SDK's models. This project sees only the SDK's public
/// types, so the source generator meets the models as it does in an application; a warning fails the build.
/// </summary>
public sealed partial class OwnJsonContextTests
{
    private const string Message = """{"id":"msg_1","time":{"created":1},"text":"hi","type":"user"}""";

    [Test]
    public async Task An_Open_Enum_Should_Keep_Its_Wire_Text()
    {
        await AssertRoundTripAsync(new AgentChoice(AgentInfoMode.Primary, new AgentInfoMode("not-yet-known")), StoreJson.Default.AgentChoice,
            """{"Mode":"primary","Other":"not-yet-known"}""");
    }

    [Test]
    public async Task A_Union_Should_Keep_Its_Variant()
    {
        await AssertRoundTripAsync(new PromptInputFileAttachment { Uri = "data:,x", Source = new PromptFileSourceUri { Uri = "file:///a" } },
            StoreJson.Default.PromptInputFileAttachment, """{"uri":"data:,x","source":{"type":"uri","uri":"file:///a"}}""");
    }

    [Test]
    public async Task An_Optional_Member_Should_Be_Set_Null_Or_Absent()
    {
        await AssertRoundTripAsync(new SessionUpdateRequest(), StoreJson.Default.SessionUpdateRequest, "{}");
        await AssertRoundTripAsync(new SessionUpdateRequest { Title = "hello", Archived = Optional<bool?>.Null }, StoreJson.Default.SessionUpdateRequest,
            """{"title":"hello","archived":null}""");
        await AssertRoundTripAsync(
            new SessionUpdateRequest { Permissions = new([new PermissionRule { Action = "bash", Resource = "*", Effect = PermissionEffect.Ask }]) },
            StoreJson.Default.SessionUpdateRequest, """{"permissions":[{"action":"bash","resource":"*","effect":"ask"}]}""");
    }

    [Test]
    public async Task Each_Way_To_Hold_A_Model_Should_Keep_It()
    {
        const string json = "{\"Modes\":{\"a\":\"primary\"},\"Mode\":null,\"Answers\":[\"yes\",7,true],\"Direct\":" + Message + "}";

        var held = JsonSerializer.Deserialize(json, StoreJson.Default.Held)!;

        await Assert.That(held.Modes["a"]).IsEqualTo(AgentInfoMode.Primary);
        await Assert.That(held.Mode).IsNull();
        await Assert.That(held.Answers.Select(static answer => answer.Kind)).IsEquivalentTo([FormValueKind.Text, FormValueKind.Number, FormValueKind.Boolean], CollectionOrdering.Matching);
        await AssertRoundTripAsync(held, StoreJson.Default.Held, json);
    }

    [Test]
    public async Task Stored_Messages_Should_Read_Back_With_One_From_A_Newer_Server()
    {
        const string stored = "{\"SessionId\":\"ses_1\",\"Messages\":[" + Message + ",{\"type\":\"not-yet-known\",\"extra\":[1]}]}";

        var session = JsonSerializer.Deserialize(stored, StoreJson.Default.StoredSession)!;

        await Assert.That(((SessionMessageUser)session.Messages[0]).Text).IsEqualTo("hi");
        await Assert.That(session.Messages[1]).IsTypeOf<UnknownSessionMessageInfo>();
        await Assert.That(JsonSerializer.Serialize(session, StoreJson.Default.StoredSession)).IsEqualTo(stored);
    }

    [Test]
    public async Task Two_Contexts_In_Turn_Should_Each_Keep_Their_Own_Options()
    {
        var web = new StoreJson(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var session = new StoredSession("ses_1", [JsonSerializer.Deserialize(Message, StoreJson.Default.ISessionMessageInfo)!]);

        for (var turn = 0; turn < 3; turn++)
        {
            await AssertRoundTripAsync(session, StoreJson.Default.StoredSession, "{\"SessionId\":\"ses_1\",\"Messages\":[" + Message + "]}");
            await AssertRoundTripAsync(session, web.StoredSession, "{\"sessionId\":\"ses_1\",\"messages\":[" + Message + "]}");
            await AssertRoundTripAsync(new AgentChoice(AgentInfoMode.All, AgentInfoMode.Subagent), StoreJson.Default.AgentChoice, """{"Mode":"all","Other":"subagent"}""");
            await AssertRoundTripAsync(new AgentChoice(AgentInfoMode.All, AgentInfoMode.Subagent), web.AgentChoice, """{"mode":"all","other":"subagent"}""");
        }
    }

    /// <summary>The SDK reads the message of a list in its own context, so its open JSON is the SDK's map, also here.</summary>
    [Test]
    [Arguments("{}")]
    [Arguments("""{"a":1}""")]
    [Arguments("""{"a":1,"b":2,"c":3,"d":4,"e":5,"f":6,"g":7,"h":8,"i":9}""")]
    public async Task Open_Json_That_The_Sdk_Read_Should_Be_Written(string metadata)
    {
        var message = "{\"id\":\"msg_1\",\"metadata\":" + metadata + "," + Message["{\"id\":\"msg_1\",".Length..];
        var read = (SessionMessageUser)JsonSerializer.Deserialize(message, StoreJson.Default.ISessionMessageInfo)!;

        var held = JsonSerializer.Serialize(new Held(new Dictionary<string, AgentInfoMode>(StringComparer.Ordinal), Mode: null, [], read), StoreJson.Default.Held);

        await Assert.That(held).IsEqualTo("{\"Modes\":{},\"Mode\":null,\"Answers\":[],\"Direct\":" + message + "}");
        // The guide says it: a union reads a protected map in every context, a model that the context reads itself does not.
        await Assert.That((object?)read.Metadata).IsNotTypeOf<Dictionary<string, JsonElement>>();
        await Assert.That((object?)JsonSerializer.Deserialize(held, StoreJson.Default.Held)!.Direct.Metadata).IsTypeOf<Dictionary<string, JsonElement>>();
    }

    private static async Task AssertRoundTripAsync<T>(T value, JsonTypeInfo<T> metadata, string json)
    {
        await Assert.That(JsonSerializer.Serialize(value, metadata)).IsEqualTo(json);
        await Assert.That(JsonSerializer.Serialize(JsonSerializer.Deserialize(json, metadata)!, metadata)).IsEqualTo(json);
    }

    internal sealed record AgentChoice(AgentInfoMode Mode, AgentInfoMode Other);

    internal sealed record Held(IReadOnlyDictionary<string, AgentInfoMode> Modes, AgentInfoMode? Mode, IReadOnlyList<FormValue> Answers, SessionMessageUser Direct);

    internal sealed record StoredSession(string SessionId, IReadOnlyList<ISessionMessageInfo> Messages);

    [JsonSerializable(typeof(AgentChoice))]
    [JsonSerializable(typeof(Held))]
    [JsonSerializable(typeof(StoredSession))]
    [JsonSerializable(typeof(PromptInputFileAttachment))]
    [JsonSerializable(typeof(SessionUpdateRequest))]
    internal sealed partial class StoreJson : JsonSerializerContext;
}
