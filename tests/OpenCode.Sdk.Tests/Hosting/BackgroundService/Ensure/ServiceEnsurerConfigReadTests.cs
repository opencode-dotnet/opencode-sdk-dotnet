using System.Text;
using NSubstitute;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Registration;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Ensure;

public sealed class ServiceEnsurerConfigReadTests
{
    private const string Channel = "preview/a";
    private const string Version = "0.0.0-preview/a-1234";
    private readonly ServiceConfigScenario _scenario = new(Channel);
    private readonly IServiceInfoProbe _probe = Substitute.For<IServiceInfoProbe>();
    private readonly IServiceContenderSpawner _spawner = Substitute.For<IServiceContenderSpawner>();

    [Test]
    public async Task EnsureAsync_Should_Migrate_The_Registration_Before_Refusing_The_Config()
    {
        await _scenario.SeedAsync(_scenario.Paths.LegacyRegistrationFiles[0], ServiceRegistrationData.CustomChannelHashedDonor);

        await AssertRefusalAsync(new OpenCodeServerEnsureOptions { Channel = Channel });

        var migrated = await _scenario.Adapter.TryReadAllBytesAsync(_scenario.Paths.RegistrationFile, CancellationToken.None);
        await Assert.That(migrated)
            .IsEquivalentTo(Encoding.UTF8.GetBytes(ServiceRegistrationData.CustomChannelHashedDonor), CollectionOrdering.Matching);
    }

    [Test]
    public async Task EnsureAsync_Should_Refuse_The_Config_Before_Discovering_A_Compatible_Service_Under_The_Error_Policy()
    {
        await _scenario.SeedAsync(_scenario.Paths.RegistrationFile, ServiceRegistrationData.CustomChannelHashedDonor);

        await AssertRefusalAsync(new OpenCodeServerEnsureOptions
        {
            Channel = Channel,
            ExpectedVersion = Version,
            VersionPolicy = OpenCodeServerVersionPolicy.Error,
        });
    }

    [Test]
    public async Task EnsureAsync_Should_Use_The_Migrated_Donor_Environment_In_The_First_Spawn()
    {
        const string donor = """{"env":{"DONOR_ONLY":"from-legacy-config"}}""";
        await _scenario.SeedAsync(_scenario.Paths.LegacyConfigFile!, donor);
        var registration = _scenario.Paths.RegistrationFile;
        var stagedRegistration = registration + ".contender";
        await _scenario.SeedAsync(stagedRegistration, ServiceRegistrationData.CustomChannelHashedDonor);
        ReadyProbe();

        var starts = new List<IServiceContenderSpawner.ContenderStartInfo>();
        _spawner.Spawn(Arg.Any<IServiceContenderSpawner.ContenderStartInfo>()).Returns(call =>
        {
            starts.Add(call.Arg<IServiceContenderSpawner.ContenderStartInfo>());
            _scenario.Adapter.Rename(stagedRegistration, registration);
            return Substitute.For<IServiceContender>();
        });

        _ = await Ensurer().EnsureAsync(new OpenCodeServerEnsureOptions { Channel = Channel }, CancellationToken.None);

        var environment = starts.Single().Environment;
        await Assert.That(environment).ContainsKey("DONOR_ONLY");
        await Assert.That(environment["DONOR_ONLY"]).IsEqualTo("from-legacy-config");
        await Assert.That(await _scenario.ReadTextAsync(_scenario.Paths.ConfigFile!)).IsEqualTo(donor);
    }

    [Test]
    public async Task EnsureAsync_Should_Refuse_A_Config_Read_Error_Before_Probing_Or_Spawning()
    {
        await _scenario.SeedAsync(_scenario.Paths.RegistrationFile, ServiceRegistrationData.CustomChannelHashedDonor);
        var cause = new IOException("Cannot read the current config.");

        await AssertRefusalAsync(new OpenCodeServerEnsureOptions { Channel = Channel }, cause);
    }

    private async Task AssertRefusalAsync(OpenCodeServerEnsureOptions options, IOException? cause = null)
    {
        var path = _scenario.Paths.ConfigFile!;
        if (cause is null)
        {
            await _scenario.SeedAsync(path, ServiceConfigData.DisabledAsString);
        }
        else
        {
            _scenario.FileSystem.ReadAllBytesUnlessMissingAsync(path, Arg.Any<CancellationToken>())
                .Returns(Task.FromException<byte[]?>(cause));
        }
        ReadyProbe();

        var ensurer = Ensurer();
        var failure = await Assert.That(async () => await ensurer.EnsureAsync(options, CancellationToken.None)).Throws<OpenCodeServerException>();
        await ServiceConfigScenario.AssertRefusalAsync(failure, path, cause);
        await Assert.That(_probe.ReceivedCalls()).IsEmpty();
        await Assert.That(_spawner.ReceivedCalls()).IsEmpty();
    }

    private void ReadyProbe() =>
        _probe.ProbeAsync(Arg.Any<ServiceRegistration>(), Arg.Any<CancellationToken>())
            .Returns(new ServiceProbeResult(ServiceState.Ready, Version, TimedOut: false, Compatible: true));

    private ServiceEnsurer Ensurer()
    {
        var handoff = Substitute.For<IServicePtyHandoff>();
        handoff.EnvironmentAsync(Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string>?>(), Arg.Any<CancellationToken>())
            .Returns(call => (call.Arg<IReadOnlyDictionary<string, string>?>() ?? Enumerable.Empty<KeyValuePair<string, string>>())
                .ToDictionary(static entry => entry.Key, static entry => (string?)entry.Value, StringComparer.Ordinal));
        handoff.CompleteAsync(Arg.Any<string>(), Arg.Any<ServiceRegistration>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var executable = new ExecutableResolver(new ExecutableSearchEnvironment
        {
            IsWindows = false,
            SearchPath = "/bin",
            SearchExtensions = null,
            CurrentDirectory = "/",
            FileExists = static _ => true,
        });
        return new ServiceEnsurer(_scenario.Environment, _scenario.FileSystem, _probe, _spawner, handoff,
            Substitute.For<IServiceProcessControl>(), _scenario.Time, executable, ServiceTiming.Default);
    }
}
