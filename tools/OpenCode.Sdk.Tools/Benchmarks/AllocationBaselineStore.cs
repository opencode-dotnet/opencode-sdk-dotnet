using System.Globalization;
using System.IO.Abstractions;
using OpenCode.Sdk.Tools.Benchmarks.Models;

namespace OpenCode.Sdk.Tools.Benchmarks;

/// <summary>Reads and writes the recorded allocations: one line per runtime and case, with the bytes and the tolerance in percent.</summary>
internal sealed class AllocationBaselineStore
{
    public const string RelativePath = "tests/OpenCode.Sdk.Performance.Tests/allocation-baseline.txt";

    private readonly IFileSystem _fileSystem;

    public AllocationBaselineStore(IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
    }

    public async Task<IReadOnlyList<AllocationBaselineRow>> ReadAsync(CancellationToken cancellationToken)
    {
        var lines = await _fileSystem.File.ReadAllLinesAsync(RelativePath, cancellationToken).ConfigureAwait(false);
        return [.. lines.Select(ParseLine)];
    }

    public Task WriteAsync(IEnumerable<AllocationBaselineRow> rows, CancellationToken cancellationToken)
    {
        var lines = rows
            .OrderBy(static row => row.Runtime, StringComparer.Ordinal)
            .ThenBy(static row => row.CaseLabel, StringComparer.Ordinal)
            .Select(static row => string.Create(CultureInfo.InvariantCulture, $"{row.Runtime}\t{row.CaseLabel}\t{row.Bytes}\t{row.TolerancePercent}\n"));
        return _fileSystem.File.WriteAllTextAsync(RelativePath, string.Concat(lines), cancellationToken);
    }

    private static AllocationBaselineRow ParseLine(string line) =>
        line.Split('\t') is [var runtime, var caseLabel, var bytesText, var toleranceText]
        && long.TryParse(bytesText, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
        && int.TryParse(toleranceText, NumberStyles.None, CultureInfo.InvariantCulture, out var tolerance)
            ? new AllocationBaselineRow(runtime, caseLabel, bytes, tolerance)
            : throw new BenchmarkRunException($"'{RelativePath}' has a line that is not 'runtime, case, bytes, tolerance' separated by tabs: '{line}'.");
}
