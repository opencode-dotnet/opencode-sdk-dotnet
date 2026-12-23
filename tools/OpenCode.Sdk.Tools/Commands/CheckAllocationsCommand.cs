using System.ComponentModel;
using System.Globalization;
using OpenCode.Sdk.Tools.Benchmarks;
using OpenCode.Sdk.Tools.Benchmarks.Models;
using OpenCode.Sdk.Tools.Infrastructure;
using Spectre.Console;
using Spectre.Console.Cli;

namespace OpenCode.Sdk.Tools.Commands;

/// <summary>
/// The allocation gate: fails when a measured case allocates more than its recorded bytes and
/// tolerance, or clearly less, so that a saving is recorded and cannot be lost again. A case without
/// a recorded number and an expected case that was not measured fail too, because a renamed
/// benchmark would otherwise leave the gate in silence.
/// </summary>
internal sealed class CheckAllocationsCommand : AsyncCommand<CheckAllocationsCommand.Settings>
{
    private const int NewRowTolerancePercent = 2;

    private readonly IAnsiConsole _console;
    private readonly BenchmarkRunReader _runReader;
    private readonly AllocationBaselineStore _store;

    public CheckAllocationsCommand(IAnsiConsole console, BenchmarkRunReader runReader, AllocationBaselineStore store)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(runReader);
        ArgumentNullException.ThrowIfNull(store);

        _console = console;
        _runReader = runReader;
        _store = store;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        var measured = await _runReader.ReadAsync(settings.RunPath, cancellationToken).ConfigureAwait(false);
        if (measured.FirstOrDefault(static runCase => runCase.IsNa) is { } failed)
        {
            throw new BenchmarkRunException($"Benchmark case '{failed.CaseLabel}' ({failed.Runtime}) failed, so the run has no number for it.");
        }

        // Only a failed case has no bytes, and the run holds none.
        var cases = measured.Select(static runCase => new AllocationBaselineRow(runCase.Runtime, runCase.CaseLabel, runCase.AllocatedBytes!.Value, NewRowTolerancePercent)).ToArray();
        var recorded = (await _store.ReadAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(static row => (row.Runtime, row.CaseLabel));
        if (settings.Write)
        {
            foreach (var row in cases)
            {
                var key = (row.Runtime, row.CaseLabel);
                recorded[key] = recorded.TryGetValue(key, out var known) ? known with { Bytes = row.Bytes } : row;
            }

            await _store.WriteAsync(recorded.Values, cancellationToken).ConfigureAwait(false);
            _console.MarkupLineUnwrapped($"[green]Recorded {Bytes(cases.Length)} cases in {AllocationBaselineStore.RelativePath}.[/]");
            return 0;
        }

        var findings = cases.Select(row => Judge(row, recorded.GetValueOrDefault((row.Runtime, row.CaseLabel))))
            .Concat(Missing(cases, recorded.Values, settings.ExpectedCases))
            .OfType<string>()
            .ToArray();
        foreach (var finding in findings)
        {
            _console.MarkupLineUnwrapped($"[red]{Markup.Escape(finding)}[/]");
        }

        _console.MarkupLineUnwrapped(findings.Length == 0
            ? $"[green]Allocation gate passed:[/] {Bytes(cases.Length)} cases."
            : $"[red]Allocation gate failed.[/] To record this run's numbers: check-allocations <run folder> --write, then commit {AllocationBaselineStore.RelativePath}.");
        return findings.Length == 0 ? 0 : 1;
    }

    private static string? Judge(AllocationBaselineRow measured, AllocationBaselineRow? recorded)
    {
        var name = $"{measured.CaseLabel} ({measured.Runtime})";
        if (recorded is null)
        {
            return $"{name}: {Bytes(measured.Bytes)} B measured, nothing recorded. Record this case.";
        }

        var numbers = $"{name}: {Bytes(recorded.Bytes)} B recorded, {Bytes(measured.Bytes)} B measured, {Bytes(recorded.Tolerance)} B tolerance.";
        return (measured.Bytes - recorded.Bytes) switch
        {
            var delta when delta > recorded.Tolerance => $"{numbers} It allocates more: remove the allocation, or record the new number and give the reason in the pull request.",
            var delta when delta < -recorded.Tolerance => $"{numbers} It allocates less: lower the baseline, so that the saving stays.",
            _ => null,
        };
    }

    private static IEnumerable<string> Missing(AllocationBaselineRow[] measured, IEnumerable<AllocationBaselineRow> recorded, int? expectedCases)
    {
        if (expectedCases is { } expected)
        {
            return measured.Length == expected
                ? []
                : [$"The run measured {Bytes(measured.Length)} cases and {Bytes(expected)} were expected: a benchmark in the filter was renamed or removed."];
        }

        var runtimes = measured.Select(static row => row.Runtime).ToHashSet(StringComparer.Ordinal);
        var keys = measured.Select(static row => (row.Runtime, row.CaseLabel)).ToHashSet();
        return recorded
            .Where(row => runtimes.Contains(row.Runtime) && !keys.Contains((row.Runtime, row.CaseLabel)))
            .Select(static row => $"{row.CaseLabel} ({row.Runtime}): recorded, but not measured. Remove its line if the benchmark is gone.");
    }

    private static string Bytes(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    internal sealed class Settings : GlobalSettings
    {
        [CommandArgument(0, "<RUN>")]
        [Description("Benchmark run folder (or its results/ folder), measured on CI's machines with --job short.")]
        public string RunPath { get; init; } = string.Empty;

        [CommandOption("--expect-cases <COUNT>")]
        [Description("How many cases a filtered run must hold. Without it, the run must hold every recorded case of its runtime.")]
        public int? ExpectedCases { get; init; }

        [CommandOption("--write")]
        [Description("Record this run's numbers instead of checking them.")]
        public bool Write { get; init; }
    }
}
