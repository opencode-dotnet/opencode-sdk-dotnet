using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Serialization.Support;
using OpenCode.Sdk.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Serialization;

/// <summary>
/// Characterizes the converter behind every <c>IReadOnlyDictionary&lt;string, JsonElement&gt;</c>
/// member: a value reads as System.Text.Json's own dictionary converter gives it.
/// </summary>
/// <remarks>
/// One non-disposable document backs a dictionary's non-literal values. The cases cover lifetime,
/// immutability, clone and equality, duplicates, order, the empty object, nulls and the written
/// bytes. One tool state stands for every such member, because all bind the converter through the context.
/// </remarks>
public sealed class JsonElementDictionaryJsonConverterTests
{
    private const string ValueKindsFixture = "Serialization.json-element-dictionary-value-kinds.json";

    private const string DuplicateKeysFixture = "Serialization.json-element-dictionary-duplicate-keys.json";

    private const string EmptyObjectFixture = "Serialization.json-element-dictionary-empty-object.json";

    private readonly FixtureLoader _fixtures = new();

    private readonly GeneratedJsonSerializer _serializer = new();

    public static IEnumerable<Func<ExpectedJsonValue>> ValueKinds() =>
    [
        () => new ExpectedJsonValue("text", JsonValueKind.String, "\"hello\""),
        () => new ExpectedJsonValue("count", JsonValueKind.Number, "3"),
        () => new ExpectedJsonValue("flag", JsonValueKind.True, "true"),
        () => new ExpectedJsonValue("none", JsonValueKind.Null, "null"),
        () => new ExpectedJsonValue("list", JsonValueKind.Array, "[1,\"two\"]"),
        () => new ExpectedJsonValue("nested", JsonValueKind.Object, "{\"k\":\"v\"}"),
        () => new ExpectedJsonValue("flagAgain", JsonValueKind.True, "true"),
        () => new ExpectedJsonValue("off", JsonValueKind.False, "false"),
        () => new ExpectedJsonValue("offAgain", JsonValueKind.False, "false"),
        () => new ExpectedJsonValue("noneAgain", JsonValueKind.Null, "null"),
    ];

    /// <summary>
    /// Each value outlives the reader and the caller's buffer: the document is a copy the
    /// dictionary owns, and nothing disposes it.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(ValueKinds))]
    public async Task Read_Should_Keep_A_Value_Readable_After_The_Source_Buffer_Is_Cleared(ExpectedJsonValue expected)
    {
        var utf8 = Encoding.UTF8.GetBytes(_fixtures.LoadJson(ValueKindsFixture));
        var state = JsonSerializer.Deserialize(utf8, OpenCodeJsonContext.Default.SessionMessageToolStateCompleted)
                    ?? throw new JsonException("The value-kinds fixture deserialized to null.");
        Array.Clear(utf8, 0, utf8.Length);

        var value = state.Input[expected.Key];

        await Assert.That(value.ValueKind).IsEqualTo(expected.Kind);
        await Assert.That(value.GetRawText()).IsEqualTo(expected.RawText);
    }

    /// <summary>The map is the SDK's reading of an answer: no cast gives a way to change it, however many entries it has.</summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(SmallJsonMap.MaxCount)]
    [Arguments(SmallJsonMap.MaxCount + 1)]
    public async Task Read_Should_Create_A_Map_That_No_Cast_Can_Change(int count)
    {
        var map = ReadMap(ObjectOf(count));

        await Assert.That(map.Count).IsEqualTo(count);
        await Assert.That(map is Dictionary<string, JsonElement>).IsFalse();
        await Assert.That(map is ICollection<KeyValuePair<string, JsonElement>> { IsReadOnly: false }).IsFalse();
    }

    /// <summary>Small and large maps are two types, and both answer as a dictionary does.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(SmallJsonMap.MaxCount)]
    [Arguments(SmallJsonMap.MaxCount + 1)]
    public async Task Read_Should_Create_A_Map_That_Answers_Like_A_Dictionary(int count)
    {
        var json = ObjectOf(count);
        using var document = JsonDocument.Parse(json);
        var expected = document.RootElement.EnumerateObject().ToDictionary(static member => member.Name, static member => member.Value, StringComparer.Ordinal);

        var map = ReadMap(json);

        await Assert.That(map.Keys).IsEquivalentTo(expected.Keys, CollectionOrdering.Matching);
        await Assert.That(map.Values.Select(static value => value.GetRawText())).IsEquivalentTo(expected.Values.Select(static value => value.GetRawText()), CollectionOrdering.Matching);
        await Assert.That(map.Select(static entry => entry.Key + entry.Value.GetRawText())).IsEquivalentTo(expected.Select(static entry => entry.Key + entry.Value.GetRawText()), CollectionOrdering.Matching);
        await Assert.That(map).ContainsKey("key0");
        await Assert.That(map).DoesNotContainKey("KEY0");
        await Assert.That(map.TryGetValue("missing", out var missing)).IsFalse();
        await Assert.That(missing.ValueKind).IsEqualTo(JsonValueKind.Undefined);
        _ = await Assert.That(() => map["missing"]).ThrowsExactly<KeyNotFoundException>();
        _ = await Assert.That(() => map[null!]).ThrowsExactly<ArgumentNullException>();
    }

    /// <summary>
    /// Clone keeps the text, two reads of one body are deeply equal value by value, repeated values
    /// are deeply equal, and record equality still compares the dictionary by reference.
    /// </summary>
    [Test]
    public async Task Read_Should_Keep_Clone_Deep_Equality_And_Reference_Record_Equality()
    {
        var first = Read(ValueKindsFixture);
        var second = Read(ValueKindsFixture);
        var deepEquality = EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals, static element => (int)element.ValueKind);

        foreach (var entry in first.Input)
        {
            await Assert.That(entry.Value.Clone().GetRawText()).IsEqualTo(entry.Value.GetRawText());
            await Assert.That(second.Input[entry.Key]).IsEqualTo(entry.Value, deepEquality);
        }

        await Assert.That(first.Input.Values.Distinct(deepEquality).Count()).IsEqualTo(7);
        await Assert.That(first with { }).IsEqualTo(first);
        await Assert.That(first with { Input = second.Input, }).IsNotEqualTo(first);
    }

    [Test]
    [Arguments(2)]
    [Arguments(SmallJsonMap.MaxCount + 1)]
    public async Task Read_Should_Keep_The_First_Position_And_The_Last_Value_Of_A_Duplicate_Key(int count)
    {
        var json = ObjectOf(count);

        var map = ReadMap(json[..^1] + ",\"key0\":\"last\"}");

        await Assert.That(map.Keys).IsEquivalentTo(ReadMap(json).Keys, CollectionOrdering.Matching);
        await Assert.That(map["key0"].GetString()).IsEqualTo("last");
        await Assert.That(map["key1"].GetRawText()).IsEqualTo("1");
    }

    /// <summary>
    /// The SDK never turns duplicates off; a context that does sees the converter refuse them, as
    /// System.Text.Json's own dictionary converter does.
    /// </summary>
    /// <remarks>
    /// Options passed to a context's constructor do not receive the source-generation converters,
    /// so the test adds the converter itself instead of reading through System.Text.Json's own.
    /// </remarks>
    [Test]
    public async Task Read_Should_Throw_JsonException_For_A_Duplicate_Key_When_The_Options_Disallow_Duplicates()
    {
        var options = new JsonSerializerOptions { AllowDuplicateProperties = false, };
        options.Converters.Add(new JsonElementDictionaryJsonConverter());
        var context = new OpenCodeJsonContext(options);
        var json = _fixtures.LoadJson(DuplicateKeysFixture);

        _ = await Assert.That(() => JsonSerializer.Deserialize(json, context.SessionMessageToolStateCompleted))
            .ThrowsExactly<JsonException>();
    }

    [Test]
    public async Task Read_Should_Enumerate_The_Entries_In_Json_Order()
    {
        var state = Read(ValueKindsFixture);
        string[] expected = [.. ValueKinds().Select(static row => row().Key)];

        await Assert.That(state.Input.Select(static entry => entry.Key).ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    /// <summary>
    /// An empty object needs no document, and the reader stops on the object's end so the next member is read.
    /// </summary>
    [Test]
    public async Task Read_Should_Read_The_Next_Member_After_An_Empty_Object()
    {
        var state = Read(EmptyObjectFixture);

        await Assert.That(state.Input).IsEmpty();
        await Assert.That(state.Metadata!["after"].ValueKind).IsEqualTo(JsonValueKind.True);
    }

    [Test]
    public async Task Read_Should_Keep_A_Null_Entry_And_Leave_A_Null_Optional_Member_Null()
    {
        var state = Read("Serialization.json-element-dictionary-null-entry.json");
        string[] expectedKeys = ["cleared"];

        await Assert.That(state.Input.Keys.ToArray()).IsEquivalentTo(expectedKeys, CollectionOrdering.Matching);
        await Assert.That(state.Input["cleared"].ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(state.Metadata).IsNull();
    }

    [Test]
    [Arguments("Serialization.json-element-dictionary-null-required.json")]
    [Arguments("Serialization.json-element-dictionary-array-token.json")]
    [Arguments("Serialization.json-element-dictionary-string-token.json")]
    public async Task Read_Should_Throw_JsonException_When_A_Required_Member_Is_Null_Or_Not_An_Object(string fixtureName)
    {
        var json = _fixtures.LoadJson(fixtureName);

        _ = await Assert.That(() => _serializer.Deserialize<SessionMessageToolStateCompleted>(json))
            .ThrowsExactly<JsonException>();
    }

    /// <summary>
    /// The writer re-encodes every key and string value as System.Text.Json's dictionary converter
    /// does, so the wire spelling of the read body does not survive and no value is dropped.
    /// </summary>
    [Test]
    public async Task Write_Should_Write_Every_Entry_In_Order_Through_The_Writer_Encoder()
    {
        var request = _serializer.Deserialize<SessionCreateRequest>(_fixtures.LoadJson("Serialization.json-element-dictionary-write-input.json"));

        var written = _serializer.Serialize(request);

        await Assert.That(written).IsEqualTo(_fixtures.LoadJson("Serialization.json-element-dictionary-write-expected.json"));
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(SmallJsonMap.MaxCount)]
    [Arguments(SmallJsonMap.MaxCount + 1)]
    public async Task Write_Should_Write_A_Map_That_Was_Read(int count)
    {
        var json = ObjectOf(count);

        var written = _serializer.Serialize(_serializer.Deserialize<SessionMessageToolStateCompleted>(StateWith(json)));

        await Assert.That(written).Contains("\"input\":" + json);
    }

    /// <summary>An application can give a dictionary of its own kind; it is written as one that was read.</summary>
    [Test]
    public async Task Write_Should_Write_Every_Entry_Of_Another_Kind_Of_Dictionary()
    {
        var request = _serializer.Deserialize<SessionCreateRequest>(_fixtures.LoadJson("Serialization.json-element-dictionary-write-input.json"));

        var other = new ReadOnlyDictionary<string, JsonElement>(request.Metadata.Value!.ToDictionary(static entry => entry.Key, static entry => entry.Value, StringComparer.Ordinal));

        var written = _serializer.Serialize(request with { Metadata = other });

        await Assert.That(written).IsEqualTo(_serializer.Serialize(request));
    }

    private static string ObjectOf(int count) =>
        "{" + string.Join(',', Enumerable.Range(0, count).Select(static index => index.ToString(CultureInfo.InvariantCulture)).Select(static index => $"\"key{index}\":{index}")) + "}";

    private static string StateWith(string input) => "{\"status\":\"completed\",\"input\":" + input + ",\"content\":[]}";

    private IReadOnlyDictionary<string, JsonElement> ReadMap(string json) =>
        _serializer.Deserialize<SessionMessageToolStateCompleted>(StateWith(json)).Input;

    private SessionMessageToolStateCompleted Read(string fixtureName) =>
        _serializer.Deserialize<SessionMessageToolStateCompleted>(_fixtures.LoadJson(fixtureName));
}
