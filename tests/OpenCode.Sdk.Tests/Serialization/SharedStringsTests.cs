using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Serialization;

/// <summary>A shared string must save an allocation and never be another value's text.</summary>
public sealed class SharedStringsTests
{
    private const string Id = "ses_5a1c9e0b7ffeXk2mQ8vT4rWz1L";

    [Test]
    public async Task Read_Should_Hand_Out_One_String_Within_A_Table_And_A_New_One_Outside()
    {
        var table = new SharedStrings();
        var first = Read(table, Id);

        await Assert.That(first).IsEqualTo(Id);
        await Assert.That(Read(table, Id)).IsSameReferenceAs(first);
        await Assert.That(Read(new SharedStrings(), Id)).IsNotSameReferenceAs(first);
        await Assert.That(Read(table: null, Id)).IsNotSameReferenceAs(first);
    }

    [Test]
    [Arguments("evt_5a1c9e0b7ffeXk2mQ8vT4rWz1L")]
    [Arguments("a text of sixty-five characters, one more than the table accepts!")]
    public async Task Read_Should_Not_Keep_A_Value_That_Does_Not_Repeat_Or_Is_Too_Long(string value)
    {
        var table = new SharedStrings();
        var first = Read(table, value);

        await Assert.That(first).IsEqualTo(value);
        await Assert.That(Read(table, value)).IsNotSameReferenceAs(first);
    }

    [Test]
    [Arguments("true")]
    [Arguments("123")]
    public async Task Read_Should_Refuse_A_Token_That_Is_No_String_Though_Its_Text_Is_Known(string text)
    {
        var table = new SharedStrings();
        _ = Read(table, text);

        _ = await Assert.That(() => ReadToken(table, text)).Throws<InvalidOperationException>();
    }

    /// <summary>
    /// 94,000 values for 128 places, so nearly every read meets another value in its place: IDs that differ in one
    /// character, and texts whose bytes in the JSON have the numbers of another text's characters.
    /// </summary>
    [Test]
    public async Task Read_Should_Never_Return_Another_Values_Text()
    {
        var values = Enumerable.Range(0, 64).SelectMany(static length => Enumerable.Range(0, length).SelectMany(position => "aZ"
                .Select(letter => new string('x', position) + letter + new string('x', length - position - 1))))
            .Concat(Enumerable.Range(0, 18_000).Select(static number => number.ToString(CultureInfo.InvariantCulture))
                .SelectMany(static number => new[] { "\u00c3\u00a9" + number, "\u00e9" + number, "\U0001F600" + number, @"\\" + number, @"\" + number }))
            .ToArray();
        var table = new SharedStrings();

        var wrong = values.Concat(values.Reverse()).Where(value => !string.Equals(Read(table, value), value, StringComparison.Ordinal));

        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    public async Task SubscribeAsync_Should_Share_Strings_Within_A_Connection_And_Not_Between_Clients()
    {
        var frame = new FixtureLoader().LoadJson("Events.session-created.json");
        async Task<string[]> SessionsAsync()
        {
            using var server = new ScriptedEventServer(_ => ScriptedEventServer.StreamOf(WireBodyData.Frames(ScriptedEventServer.Connected, frame, frame)));
            var events = await server.Events.SubscribeAsync().Take(3).ToArrayAsync().AsTask().WaitAsync(HangGuard.Bound);
            return [.. events.OfType<SessionCreated>().Select(static created => created.Data.SessionId)];
        }

        var one = await SessionsAsync();
        var other = await SessionsAsync();

        await Assert.That(one[1]).IsSameReferenceAs(one[0]);
        await Assert.That(other[0]).IsEqualTo(one[0]);
        await Assert.That(other[0]).IsNotSameReferenceAs(one[0]);
    }

    private static string? Read(SharedStrings? table, string value) =>
        ReadToken(table, "\"" + JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(value) + "\"");

    private static string? ReadToken(SharedStrings? table, string json)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        _ = reader.Read();
        SharedStrings.Reading = table;
        try
        {
            return SharedStrings.Read(ref reader);
        }
        finally
        {
            SharedStrings.Reading = null;
        }
    }
}
