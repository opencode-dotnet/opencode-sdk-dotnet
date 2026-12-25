using OpenCode.Sdk.Models;

namespace OpenCode.Playground.Hq.Features.Conversation;

/// <summary>The identity and outcome shared by a stored or live compaction row.</summary>
public sealed record CompactionMarker(string Id, CompactionState State, TokenUsageInfo? Tokens = null, SessionStructuredError? Error = null)
{
    /// <summary>Whether the provider compacted natively, used only to recognize a settled copy.</summary>
    internal bool Native { get; init; }

    internal ConversationLine ToLine(string text = "") => new("compaction", text, Compaction: this);

    internal bool HasSameOutcome(CompactionMarker other) =>
        (State, Native, Tokens, Error?.Type, Error?.Message) == (other.State, other.Native, other.Tokens, other.Error?.Type, other.Error?.Message);
}
