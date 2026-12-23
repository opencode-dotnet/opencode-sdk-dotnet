using System.IO.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenCode.Sdk.Tools.Benchmarks;
using OpenCode.Sdk.Tools.Clones;
using OpenCode.Sdk.Tools.Commands;
using OpenCode.Sdk.Tools.Generator;
using OpenCode.Sdk.Tools.Generator.Binding;
using OpenCode.Sdk.Tools.Generator.Binding.Abstractions;
using OpenCode.Sdk.Tools.Generator.Ingestion;
using OpenCode.Sdk.Tools.Generator.Ingestion.Abstractions;
using OpenCode.Sdk.Tools.Generator.Refresh;
using OpenCode.Sdk.Tools.Generator.Refresh.Abstractions;
using OpenCode.Sdk.Tools.Infrastructure;
using OpenCode.Sdk.Tools.Infrastructure.Logging;
using OpenCode.Sdk.Tools.Output;
using OpenCode.Sdk.Tools.Output.Abstractions;
using OpenCode.Sdk.Tools.TestRoster;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Extensions.DependencyInjection;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tools;

/// <summary>Composition root for the repo tool: DI registrar plus the command surface.</summary>
public static class ToolApp
{
    /// <summary>Builds the tool's complete production service collection.</summary>
    internal static ServiceCollection CreateServices(Action<IServiceCollection>? overrideServices = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFileSystem, RealFileSystem>();
        services.AddSingleton(AnsiConsole.Console);
        services.AddSingleton<ToolLoggingOptions>();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<ILoggerProvider, SpectreConsoleLoggerProvider>();
        services.AddSingleton<ILoggerProvider, FileLoggerProvider>();
        services.AddSingleton<ISpecIngestion, SpecIngestion>();
        services.AddSingleton<OperationSelectionLoader>();
        services.AddSingleton<CurationLoader>();
        services.AddSingleton<ISpecBinder, SpecBinder>();
        services.AddSingleton<PendingOperationBindabilityProbe>();
        services.AddSingleton<IProjectFormatter, CliWrapProjectFormatter>();
        services.AddSingleton<PlacementValidator>();
        services.AddSingleton<ManifestStore>();
        services.AddSingleton<StagedWrite>();
        services.AddSingleton<GenerationMirror>();
        services.AddSingleton<IGenerationWriter, GenerationWriter>();
        services.AddSingleton<GenerationCoordinator>();
        services.AddSingleton<IProcessRunner, CliWrapProcessRunner>();
        services.AddSingleton<PatchSetLoader>();
        services.AddSingleton<SourceWatchLoader>();
        services.AddSingleton<WatchedSourceReader>();
        services.AddSingleton<SnapshotGenerator>();
        services.AddSingleton<SnapshotStateReader>();
        services.AddSingleton<SnapshotVerifier>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SnapshotApplyPlanner>();
        services.AddSingleton<SnapshotApplyCommitter>();
        services.AddSingleton<SnapshotSynchronizer>();
        services.AddSingleton<BenchmarkRunReader>();
        services.AddSingleton<AllocationBaselineStore>();
        services.AddSingleton<TestRosterLoader>();
        services.AddSingleton<TrxRunReader>();
        services.AddSingleton<CloneDetector>();
        services.AddSingleton<ICommandInterceptor, GlobalOptionsInterceptor>();

        overrideServices?.Invoke(services);
        return services;
    }

    /// <summary>Builds the DI registrar; tests inject service overrides.</summary>
    internal static DependencyInjectionRegistrar CreateRegistrar(Action<IServiceCollection>? overrideServices = null)
    {
        return new DependencyInjectionRegistrar(CreateServices(overrideServices));
    }

    /// <summary>Registers the command surface; shared by the app and <c>CommandAppTester</c>.</summary>
    internal static void Configure(IConfigurator configurator) => Configure(configurator, CancellationToken.None);

    internal static void Configure(IConfigurator configurator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configurator);

        configurator.SetApplicationName("opencode-tool");
        configurator.SetExceptionHandler((exception, _) =>
            new ToolExceptionHandler(configurator.Settings.Console ?? AnsiConsole.Console)
                .Handle(exception, configurator.Settings.CancellationExitCode, cancellationToken));
        configurator
            .AddCommand<GenerateCommand>("generate")
            .WithDescription("Regenerate the SDK model layer from spec/openapi.json.");
        configurator
            .AddCommand<CompareBenchmarksCommand>("compare-benchmarks")
            .WithDescription("Compare two BenchmarkDotNet run folders by exact allocated bytes and median time.");
        configurator
            .AddCommand<CheckAllocationsCommand>("check-allocations")
            .WithDescription("Fail when a benchmark run allocates more, or clearly less, than the recorded baseline.");
        configurator
            .AddCommand<RefreshSpecCommand>("refresh-spec")
            .WithDescription("Prepare, verify, or apply a receipt-governed snapshot refresh (ADR-0020).");
        configurator
            .AddCommand<VerifyTestRosterCommand>("verify-test-roster")
            .WithDescription("Verify a CI test pass's TRX results against the committed tests/test-roster.json, fail-closed.");
        configurator
            .AddCommand<MergeGroupReuseCommand>("merge-group-reuse")
            .WithDescription("Reuse a green PR result only when raw facts prove the same tested tree.");
        configurator
            .AddCommand<VerifyClonesCommand>("verify-clones")
            .WithDescription("Run the pinned clone detector: hand-written src/ and tools/ against their baselines, tests and generated output reported.");
    }

    /// <summary>Runs the tool and cancels it when an interrupt signal arrives.</summary>
    public static async Task<int> RunUntilInterruptedAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        using var interrupts = new ToolInterrupts();
        return await interrupts.RunAsync(token => RunAsync(args, token)).ConfigureAwait(false);
    }

    /// <summary>Runs the tool with the caller's cancellation token.</summary>
    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default) =>
        RunAsync(args, cancellationToken, null);

    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken,
        Action<IServiceCollection>? overrideServices = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        using var registrar = CreateRegistrar(overrideServices);
        var app = new CommandApp(registrar);
        app.Configure(configurator => Configure(configurator, cancellationToken));
        return await app.RunAsync(args, cancellationToken).ConfigureAwait(false);
    }
}
