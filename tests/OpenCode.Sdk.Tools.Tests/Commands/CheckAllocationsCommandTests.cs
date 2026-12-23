using System.Globalization;
using OpenCode.Sdk.Tools.Tests.Support;
using Spectre.Console.Cli.Testing;
using Spectre.Console.Testing;
using Testably.Abstractions.Testing;

namespace OpenCode.Sdk.Tools.Tests.Commands;

public sealed class CheckAllocationsCommandTests
{
    private const string BaselinePath = "tests/OpenCode.Sdk.Performance.Tests/allocation-baseline.txt";

    /// <summary>The run holds 2,376 B for the varied row; the other four rows are recorded as measured.</summary>
    [Test]
    [Arguments(2360, 0, 0, "Allocation gate passed: 5 cases.")]
    [Arguments(2359, 0, 1, "2,359 B recorded, 2,376 B measured, 16 B tolerance. It allocates more:")]
    [Arguments(2392, 0, 0, "Allocation gate passed: 5 cases.")]
    [Arguments(2393, 0, 1, "2,393 B recorded, 2,376 B measured, 16 B tolerance. It allocates less: lower the baseline")]
    [Arguments(2285, 4, 0, "Allocation gate passed: 5 cases.")]
    [Arguments(2284, 4, 1, "2,284 B recorded, 2,376 B measured, 91 B tolerance. It allocates more:")]
    public async Task Execute_Should_Fail_A_Row_Outside_Its_Tolerance_In_Either_Direction(int recorded, int tolerance, int exitCode, string expected)
    {
        var result = await CheckAsync(await StoreAsync(Baseline(recorded, tolerance)));

        await Assert.That(result.ExitCode).IsEqualTo(exitCode);
        await Assert.That(result.Output).Contains(expected);
    }

    [Test]
    public async Task Execute_Should_Fail_A_Case_On_Only_One_Side()
    {
        const string renamed = "Health/OldName [Fixture=health]";
        var baseline = Baseline(2376, 2).Replace("Health/GetVersionAsync [Fixture=health]", renamed, StringComparison.Ordinal);

        var result = await CheckAsync(await StoreAsync(baseline));

        await Assert.That(result.ExitCode).IsEqualTo(1);
        await Assert.That(result.Output).Contains("Health/GetVersionAsync [Fixture=health] (.NET 10.0): 96 B measured, nothing recorded.");
        await Assert.That(result.Output).Contains($"{renamed} (.NET 10.0): recorded, but not measured.");
        await Assert.That(result.Output).DoesNotContain(".NET 11.0");
    }

    [Test]
    [Arguments("5", 0)]
    [Arguments("6", 1)]
    [Arguments("4", 1)]
    public async Task Execute_Should_Hold_A_Filtered_Run_To_Its_Case_Count(string count, int exitCode)
    {
        var fileSystem = await StoreAsync(Baseline(2376, 2) + ".NET 10.0\tHealth/NotInTheFilter\t1\t2\n");

        var result = await CheckAsync(fileSystem, "--expect-cases", count);

        await Assert.That(result.ExitCode).IsEqualTo(exitCode);
    }

    [Test]
    public async Task Write_Should_Record_The_Run_And_Keep_Tolerances_And_Other_Runtimes()
    {
        const string newCase = ".NET 10.0\tHealth/GetVersionAsync [Fixture=health]\t96\t2\n";
        var fileSystem = await StoreAsync(Baseline(1, 9).Replace(newCase, string.Empty, StringComparison.Ordinal));

        var result = await CheckAsync(fileSystem, "--write");

        await Assert.That(result.ExitCode).IsEqualTo(0);
        await Assert.That(await fileSystem.File.ReadAllTextAsync(BaselinePath)).IsEqualTo(Baseline(2376, 9));
    }

    private static string Baseline(int bytes, int tolerance) =>
        ".NET 10.0\tHealth/ExecuteWithoutAdapterAsync [Fixture=health]\t2112\t2\n"
        + string.Create(CultureInfo.InvariantCulture, $".NET 10.0\tHealth/GetHealthAsync [Fixture=health]\t{bytes}\t{tolerance}\n")
        + ".NET 10.0\tHealth/GetVersionAsync [Fixture=health]\t96\t2\n"
        + ".NET 11.0\tHealth/GetHealthAsync [Fixture=health]\t7\t2\n"
        + ".NET Framework 4.7.2\tHealth/ExecuteWithoutAdapterAsync [Fixture=health]\t4413\t2\n"
        + ".NET Framework 4.7.2\tHealth/GetHealthAsync [Fixture=health]\t4686\t2\n";

    private static async Task<MockFileSystem> StoreAsync(string baseline)
    {
        var fileSystem = BenchmarkRunData.CreateComparisonStore();
        fileSystem.Directory.CreateDirectory("tests/OpenCode.Sdk.Performance.Tests");
        await fileSystem.File.WriteAllTextAsync(BaselinePath, baseline);
        return fileSystem;
    }

    private static async Task<CommandAppResult> CheckAsync(MockFileSystem fileSystem, params string[] options)
    {
        using var console = new TestConsole();
        return await BenchmarkRunData.RunToolAsync(fileSystem, console, ["check-allocations", BenchmarkRunData.AfterDirectory, .. options]);
    }
}
