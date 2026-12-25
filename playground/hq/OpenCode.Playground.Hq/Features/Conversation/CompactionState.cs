namespace OpenCode.Playground.Hq.Features.Conversation;

/// <summary>The states of a compaction recorded in the transcript.</summary>
public enum CompactionState
{
    /// <summary>The server is compacting the session.</summary>
    Running,
    /// <summary>The server produced a compaction summary.</summary>
    Completed,
    /// <summary>The compaction ended without a summary.</summary>
    Failed,
}
