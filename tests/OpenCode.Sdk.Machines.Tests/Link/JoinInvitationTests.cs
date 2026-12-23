using System.Buffers.Text;
using System.Text;
using OpenCode.Sdk.Machines.Internal.Link;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Machines.Tests.Link;

public sealed class JoinInvitationTests
{
    private const string RecordedStart =
        "ocjoin_eyJ2IjoxLCJob21lIjoiQVFFQkFRRUJBUUVCQVFFQkFRRUJBUUVCQVFFQkFRRUJBUUVCQVFFQkFRRSIsInNlY3JldCI6IkFnSUNBZ0lDQWdJQ0FnSUNBZ0lDQWdJQ0FnSUNBZ0lDQWdJQ0FnSUNBZ0kiLCJleHBpcmVzIjoxNzY3MjI1NjAwMDAwLCJyZWFjaCI6W3sidHlwZSI6InVybCIsInVybCI6Imh0dHBzOi8vaG9tZS5leGFtcGxlIn1df";

    /// <summary>OpenCode's own example (<c>packages/core/test/machine-join.test.ts</c>): keys of 32 ones and 32 twos.</summary>
    private const string Recorded = RecordedStart + "Q";

    /// <summary>The recorded string with another last character that decodes to the same bytes.</summary>
    private const string RecordedWithStrayBits = RecordedStart + "R";

    private const string RecordedReach = """[{"type":"url","url":"https://home.example"}]""";

    private const string MixedReach = """[{"type":"iroh"},{"type":"url","url":"http://127.0.0.1:4096"},{"type":"url","url":"file:///tmp"}]""";

    [Test]
    public async Task TryParse_Should_Read_The_String_OpenCode_Recorded()
    {
        await Assert.That(JoinInvitation.TryParse(Recorded, out var invitation)).IsTrue();

        await Assert.That(invitation!.ServerKey).IsEquivalentTo(Enumerable.Repeat((byte)1, 32), CollectionOrdering.Matching);
        await Assert.That(invitation.Secret).IsEquivalentTo(Enumerable.Repeat((byte)2, 32), CollectionOrdering.Matching);
        await Assert.That(invitation.Addresses.Single().AbsoluteUri).IsEqualTo("https://home.example/");
    }

    [Test]
    public async Task TryParse_Should_Keep_Only_The_Web_Addresses()
    {
        var text = With(RecordedReach, MixedReach);

        await Assert.That(JoinInvitation.TryParse(text, out var invitation)).IsTrue();
        await Assert.That(invitation!.Addresses.Single().AbsoluteUri).IsEqualTo("http://127.0.0.1:4096/");
    }

    [Test]
    [Arguments("\"v\":1", "\"v\":2")]
    [Arguments("\"home\":\"AQEB", "\"home\":\"")]
    [Arguments("\"secret\":\"AgIC", "\"secret\":\"AgICAgIC")]
    [Arguments("1767225600000", "\"soon\"")]
    [Arguments("\"home\":\"AQEB", "\"home\":\"\\ud800")]
    [Arguments("\"type\":\"url\"", "\"type\":\"\\ud800\"")]
    [Arguments("\"url\":\"https://home.example", "\"url\":\"\\ud800")]
    public async Task TryParse_Should_Refuse_A_Wrong_Field(string part, string replacement)
    {
        ArgumentNullException.ThrowIfNull(part);

        await Assert.That(JoinInvitation.TryParse(With(part, replacement), out _)).IsFalse();
    }

    [Test]
    [Arguments("")]
    [Arguments("ocjoin_")]
    [Arguments("ocjoin_bm90IGpzb24")]
    [Arguments("opencode_eyJ2IjoxfQ")]
    [Arguments(RecordedWithStrayBits)]
    [Arguments(Recorded + "=")]
    [Arguments(Recorded + " ")]
    [Arguments(Recorded + "!")]
    public async Task TryParse_Should_Refuse_Other_Text(string text) =>
        await Assert.That(JoinInvitation.TryParse(text, out _)).IsFalse();

    /// <summary>Changes one part of the recorded string's JSON and encodes it again.</summary>
    private static string With(string part, string replacement)
    {
        const string prefix = "ocjoin_";
        var json = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(Recorded.AsSpan(prefix.Length)));
        var start = json.IndexOf(part, StringComparison.Ordinal);
        return start >= 0
            ? prefix + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json[..start] + replacement + json[(start + part.Length)..]))
            : throw new ArgumentException($"The recorded join string has no '{part}'.", nameof(part));
    }
}
