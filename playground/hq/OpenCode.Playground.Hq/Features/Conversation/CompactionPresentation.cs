using System.Globalization;

namespace OpenCode.Playground.Hq.Features.Conversation;

internal static class CompactionPresentation
{
    private const string Aborted = "aborted";
    private const string Interrupted = "compaction.interrupted";
    private static readonly string[] Units = ["", "K", "M", "B", "T"];

    public static string Label(CompactionMarker marker) => marker switch
    {
        { State: CompactionState.Running } => "Compacting",
        { State: CompactionState.Completed } => "Compacted",
        { Error.Type: Aborted } => "Session compaction cancelled",
        { Error.Type: Interrupted } => "Session compaction interrupted",
        _ => "Session compaction failed",
    };

    public static string? ErrorText(CompactionMarker marker) =>
        marker.Error is { Type: not (Aborted or Interrupted), Message.Length: > 0 } error ? error.Message : null;

    public static string? Usage(CompactionMarker marker)
    {
        if (marker.State == CompactionState.Running || marker.Tokens is not { } tokens)
        {
            return null;
        }

        var input = tokens.Input + tokens.Cache.Read + tokens.Cache.Write;
        var output = tokens.Output + tokens.Reasoning;
        return input + output > 0 ? $"{Compact(input)} in · {Compact(output)} out" : null;
    }

    private static string Compact(double value)
    {
        var unit = 0;
        while (unit < Units.Length - 1 && Rounded(value) >= 1000)
        {
            value /= 1000;
            unit++;
        }

        return Rounded(value).ToString("0.#", CultureInfo.InvariantCulture) + Units[unit];
    }

    private static double Rounded(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
