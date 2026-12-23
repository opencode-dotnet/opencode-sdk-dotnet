using System.IO.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli.Testing;
using Spectre.Console.Testing;
using Testably.Abstractions.Testing;
using Testably.Abstractions.Testing.Initializer;

namespace OpenCode.Sdk.Tools.Tests.Support;

internal static class BenchmarkRunData
{
    public const string BeforeDirectory = ".benchmarks/before";
    public const string AfterDirectory = ".benchmarks/after";
    public const string BeforeReportPath = ".benchmarks/before/results/HealthBenchmarks-report-full.json";
    public const string AfterReportPath = ".benchmarks/after/results/HealthBenchmarks-report-full.json";
    public const string BeforeFixture = "Benchmarks.health-before-report-full.json";
    public const string AfterFixture = "Benchmarks.health-after-report-full.json";

    /// <summary>A store with the fixture before/after runs at their conventional run-folder paths.</summary>
    public static MockFileSystem CreateComparisonStore()
    {
        var loader = new FixtureLoader();
        var fileSystem = new MockFileSystem();
        fileSystem.Initialize().With(
            new FileDescription(BeforeReportPath, loader.Load(BeforeFixture)),
            new FileDescription(AfterReportPath, loader.Load(AfterFixture)));
        return fileSystem;
    }

    /// <summary>Runs the tool with these arguments over the store and the console.</summary>
    public static async Task<CommandAppResult> RunToolAsync(MockFileSystem fileSystem, TestConsole console, params string[] arguments)
    {
        using var registrar = ToolApp.CreateRegistrar(services =>
        {
            services.AddSingleton<IFileSystem>(fileSystem);
            services.AddSingleton<IAnsiConsole>(console);
        });
        var tester = new CommandAppTester(registrar, new CommandAppTesterSettings(), console);
        tester.Configure(ToolApp.Configure);
        return await tester.RunAsync(arguments);
    }
}
