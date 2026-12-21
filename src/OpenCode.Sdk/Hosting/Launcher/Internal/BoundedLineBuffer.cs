using System.Diagnostics;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Retains the newest lines of one output stream under two bounds — a line count and a total
/// content length — dropping the oldest lines to satisfy both. An oversized single line keeps
/// its suffix, cut to no more than the content bound and never inside a surrogate pair: a cut
/// that would split one starts one code unit later, so a retained line never begins with half
/// a character. Any discard, an empty line included, marks the buffer truncated for good: a
/// reader is told that evidence was lost even when the lost content was zero characters.
/// Not thread-safe; the owner serializes access.
/// </summary>
internal sealed class BoundedLineBuffer
{
    private const int StderrRetainedLines = 40;
    private const int StderrRetainedCharacters = 8 * 1024;

    /// <summary>Creates the shared stderr diagnostic tail: 40 lines and 8,192 UTF-16 content characters.</summary>
    internal static BoundedLineBuffer ForStderrTail() => new(StderrRetainedLines, StderrRetainedCharacters);

    private readonly Queue<string> _lines = new();
    private readonly int _maximumLines;
    private readonly int _maximumCharacters;
    private int _characters;

    public BoundedLineBuffer(int maximumLines, int maximumCharacters)
    {
        Debug.Assert(maximumLines > 0, "A buffer retains at least one line.");
        Debug.Assert(maximumCharacters > 0, "A buffer retains at least one character.");
        _maximumLines = maximumLines;
        _maximumCharacters = maximumCharacters;
    }

    /// <summary>Gets whether any line or part of a line has ever been discarded.</summary>
    public bool Truncated { get; private set; }

    public void Append(string line)
    {
        if (line.Length > _maximumCharacters)
        {
            // A low surrogate at the cut is the second half of a character: the suffix starts
            // after it instead, one code unit shorter than the bound.
            var start = line.Length - _maximumCharacters;
            if (char.IsLowSurrogate(line[start]))
            {
                start++;
            }

            line = line[start..];
            Truncated = true;
        }

        _lines.Enqueue(line);
        _characters += line.Length;
        while (_lines.Count > _maximumLines || _characters > _maximumCharacters)
        {
            _characters -= _lines.Dequeue().Length;
            Truncated = true;
        }
    }

    /// <summary>Copies the retained lines, oldest first, into a list later appends cannot touch.</summary>
    public IReadOnlyList<string> Snapshot() => [.. _lines];
}
