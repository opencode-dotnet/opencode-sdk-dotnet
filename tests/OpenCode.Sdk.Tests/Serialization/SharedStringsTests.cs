using System.Buffers;
using System.Globalization;
using System.Net;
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

    [Test]
    [Arguments(ResponseMaterializer.SharedStringsBytes - 1, false)]
    [Arguments(ResponseMaterializer.SharedStringsBytes, true)]
    public async Task ListMessagesAsync_Should_Share_Strings_Within_One_Large_Answer(int bytes, bool shares)
    {
        using var client = ClientAnswering(MessagePage(bytes));

        var one = await AgentsAsync(client);
        var other = await AgentsAsync(client);

        await Assert.That(ReferenceEquals(one[0], one[1])).IsEqualTo(shares);
        await Assert.That(other[0]).IsEqualTo(one[0]);
        await Assert.That(other[0]).IsNotSameReferenceAs(one[0]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Materialize_Should_Leave_No_Table_Behind(bool malformed)
    {
        // Without its two closing brackets the body is still long enough for a table.
        var body = Encoding.UTF8.GetBytes(MessagePage(ResponseMaterializer.SharedStringsBytes + 2));
        using var message = new PipelineMessage
        {
            Request = new HttpRequestMessage(),
            Response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Empty) },
        };
        var rented = ArrayPool<byte>.Shared.Rent(body.Length);
        body.CopyTo(rented, 0);
        message.AdoptBody(ArrayPool<byte>.Shared, rented, malformed ? body.Length - 2 : body.Length);

        // No call around it, whose end may be on another thread.
        var failure = ReadFailure(message);
        var leftOnThisThread = SharedStrings.Reading;

        await Assert.That(failure is not null).IsEqualTo(malformed);
        await Assert.That(leftOnThisThread).IsNull();
    }

    private static OpenCodeTransportException? ReadFailure(PipelineMessage message)
    {
        try
        {
            _ = ResponseMaterializer.Materialize(message, SessionMessageListResponseAdapter.Instance);
            return null;
        }
        catch (OpenCodeTransportException failure)
        {
            return failure;
        }
    }

    private static OpenCodeClient ClientAnswering(string body) => new(new OpenCodeClientOptions
    {
        Endpoint = new Uri("http://127.0.0.1:1"),
        HttpHandler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }),
    });

    private static async Task<string[]> AgentsAsync(OpenCodeClient client)
    {
        var page = await client.Sessions.GetSessionClient("ses_1").ListMessagesAsync();
        return [.. page.Messages.OfType<SessionMessageAssistant>().Select(static message => message.Agent)];
    }

    /// <summary>Two messages of one agent, with a text that brings the page to the given length.</summary>
    private static string MessagePage(int length)
    {
        var rest = length - Page(string.Empty).Length;
        return Page(new string('x', rest / 2)) + (rest % 2 is 0 ? string.Empty : " ");

        static string Page(string text)
        {
            var message = "{\"id\":\"msg_1\",\"type\":\"assistant\",\"agent\":\"reviewer\",\"model\":{\"id\":\"m\",\"providerID\":\"p\"},"
                + "\"time\":{\"created\":1},\"content\":[{\"type\":\"text\",\"text\":\"" + text + "\"}]}";
            return "{\"data\":[" + message + "," + message + "],\"cursor\":{}}";
        }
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
