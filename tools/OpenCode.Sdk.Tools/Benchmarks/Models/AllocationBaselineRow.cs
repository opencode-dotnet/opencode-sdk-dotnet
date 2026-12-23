namespace OpenCode.Sdk.Tools.Benchmarks.Models;

/// <summary>One recorded row: what a benchmark case allocates on one runtime, and how far a run may be from it.</summary>
internal sealed record AllocationBaselineRow(string Runtime, string CaseLabel, long Bytes, int TolerancePercent)
{
    /// <summary>Runtimes round and pad small objects, so a few bytes are never a finding.</summary>
    private const long MinimumTolerance = 16;

    public long Tolerance => Math.Max(MinimumTolerance, Bytes * TolerancePercent / 100);
}
