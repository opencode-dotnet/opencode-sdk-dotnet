using System.Text;
using System.Text.Json;
using NSubstitute;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions.Testing;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Support;

/// <summary>A fresh configuration store on the canonical fake, with a recording seam decorator.</summary>
internal sealed class ServiceConfigScenario
{
    private readonly FixtureLoader _fixtures = new();

    public ServiceConfigScenario(string? channel = "local")
    {
        Root = Files.Path.Combine(Files.Path.GetTempPath(), "service-config");
        _ = Files.Directory.CreateDirectory(Root);
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME").Returns(Files.Path.Combine(Root, "config"));
        Environment.GetEnvironmentVariable("XDG_STATE_HOME").Returns(Files.Path.Combine(Root, "state"));
        Adapter = new TestablyServiceFileSystem(Files);
        FileSystem.TryReadAllBytesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Adapter.TryReadAllBytesAsync(RecordRead(call.Arg<string>()), call.Arg<CancellationToken>()));
        FileSystem.ReadAllBytesUnlessMissingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Adapter.ReadAllBytesUnlessMissingAsync(RecordRead(call.Arg<string>()), call.Arg<CancellationToken>()));
        FileSystem.When(files => files.CreateDirectory(Arg.Any<string>()))
            .Do(call => Adapter.CreateDirectory(call.Arg<string>()));
        FileSystem.WriteOwnerOnlyAsync(Arg.Any<string>(), Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>())
            .Returns(call => Adapter.WriteOwnerOnlyAsync(call.ArgAt<string>(0), call.ArgAt<ReadOnlyMemory<byte>>(1), call.ArgAt<CancellationToken>(2)));
        Environment.ProcessId.Returns(12345);
        FileSystem.TryCreateExclusiveAsync(Arg.Any<string>(), Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>())
            .Returns(call => Adapter.TryCreateExclusiveAsync(call.ArgAt<string>(0), call.ArgAt<ReadOnlyMemory<byte>>(1), call.ArgAt<CancellationToken>(2)));
        FileSystem.TryDelete(Arg.Any<string>()).Returns(call => Adapter.TryDelete(call.Arg<string>()));
        FileSystem.When(files => files.Rename(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call =>
            {
                Events.Add("rename");
                (Rename ?? Adapter.Rename)(call.ArgAt<string>(0), call.ArgAt<string>(1));
            });
        Options = new OpenCodeServiceConfigOptions { Channel = channel };
        Paths = new ServicePathResolver(Environment).Resolve(ServiceSelection.Snapshot(Options));
        ClearCalls();
    }

    public MockFileSystem Files { get; } = new();
    public IServiceEnvironment Environment { get; } = Substitute.For<IServiceEnvironment>();
    public IServiceFileSystem FileSystem { get; } = Substitute.For<IServiceFileSystem>();
    public TestablyServiceFileSystem Adapter { get; }
    public OpenCodeServiceConfigOptions Options { get; }
    public ServicePaths Paths { get; }
    public string Root { get; }
    public System.TimeProvider Time { get; set; } = System.TimeProvider.System;
    public RandomCredential Credentials { get; set; } = new(new ScriptedRandomNumberGenerator());
    public Action<string, string>? Rename { get; set; }
    public ServiceConfigStore Store => new(Environment, FileSystem, Time, Credentials);
    public ServiceConfigEditor Editor => new(Store, StopAsync);
    public List<string> Events { get; } = [];
    public List<OpenCodeServerStopOptions> Stops { get; } = [];
    public List<CancellationToken> StopTokens { get; } = [];
    public Func<OpenCodeServerStopOptions, CancellationToken, Task>? Stop { get; set; }
    public Task StopAsync(OpenCodeServerStopOptions options, CancellationToken cancellationToken)
    {
        Events.Add("stop");
        Stops.Add(options);
        StopTokens.Add(cancellationToken);
        return Stop?.Invoke(options, cancellationToken) ?? Task.CompletedTask;
    }

    public IReadOnlyList<string> WriteCalls =>
        ["CreateDirectory:" + Files.Path.GetDirectoryName(Paths.ConfigFile),
            "WriteOwnerOnlyAsync:" + Paths.ConfigFile + ".12345.tmp", "Rename:" + Paths.ConfigFile + ".12345.tmp"];

    public IReadOnlyList<string> MigrationCalls =>
        ["ReadAllBytesUnlessMissingAsync:" + Paths.ConfigFile, "TryReadAllBytesAsync:" + Paths.LegacyConfigFile,
            "TryCreateExclusiveAsync:" + Paths.ConfigFile, "ReadAllBytesUnlessMissingAsync:" + Paths.ConfigFile];

    private string RecordRead(string path)
    {
        Events.Add("read");
        return path;
    }

    public string? Initial(string name)
    {
        using var corpus = JsonDocument.Parse(_fixtures.LoadJson("BackgroundService.service-config-corpus.json"));
        return corpus.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == name)
            .GetProperty("initial").GetString();
    }

    public async Task SeedAsync(string path, string content)
        => await SeedAsync(path, Encoding.UTF8.GetBytes(content));

    public async Task SeedAsync(string path, ReadOnlyMemory<byte> content)
    {
        _ = Files.Directory.CreateDirectory(Files.Path.GetDirectoryName(path)!);
        await Assert.That(await Adapter.TryCreateExclusiveAsync(path, content, CancellationToken.None)).IsTrue();
    }

    public async Task<IOException?> SeedForReadAsync(string path, string? initial, bool unreadable)
    {
        if (initial is not null)
        {
            await SeedAsync(path, initial);
        }
        if (!unreadable)
        {
            return null;
        }

        var cause = new IOException("Cannot read the current config.");
        FileSystem.ReadAllBytesUnlessMissingAsync(path, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<byte[]?>(cause));
        return cause;
    }

    public async Task<string> ReadTextAsync(string path)
    {
        var bytes = await Adapter.TryReadAllBytesAsync(path, CancellationToken.None);
        await Assert.That(bytes).IsNotNull();
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<string> SeedDonorAsync(string name)
    {
        var initial = Initial(name)!;
        await SeedAsync(Paths.LegacyConfigFile!, initial);
        return initial;
    }

    public static async Task AssertRefusalAsync(OpenCodeServerException? failure, string path, Exception? cause = null)
    {
        await Assert.That(failure).IsNotNull();
        await Assert.That(failure.Message).IsEqualTo($"Service config '{path}' could not be read or decoded; the SDK refuses to use or rewrite it.");
        if (cause is not null)
        {
            await Assert.That(failure.InnerException).IsSameReferenceAs(cause);
        }
    }

    public async Task AssertUnchangedAsync(string path, string initial, IReadOnlyList<string> inventory)
    {
        await Assert.That(Inventory()).IsEquivalentTo(inventory, CollectionOrdering.Matching);
        await Assert.That(await Adapter.TryReadAllBytesAsync(path, CancellationToken.None))
            .IsEquivalentTo(Encoding.UTF8.GetBytes(initial), CollectionOrdering.Matching);
    }

    public IReadOnlyList<string> Inventory() =>
        [.. Files.Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Select(static path => "file:" + path)
            .Concat(Files.Directory.GetDirectories(Root, "*", SearchOption.AllDirectories).Select(static path => "directory:" + path))
            .OrderBy(static path => path, StringComparer.Ordinal)];

    public IReadOnlyList<string> Calls => [.. FileSystem.ReceivedCalls()
        .Select(static call => call.GetMethodInfo().Name + ":" + call.GetArguments()[0])];

    public void ClearCalls()
    {
        FileSystem.ClearReceivedCalls();
        Environment.ClearReceivedCalls();
        Events.Clear();
        Stops.Clear();
        StopTokens.Clear();
    }
}
