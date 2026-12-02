using System.Text;
using NSubstitute;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Registration;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Ensure;

public sealed class ServiceEnsurerConfigRefusalTests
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

    private async Task AssertRefusalAsync(OpenCodeServerEnsureOptions options)
    {
        var path = _scenario.Paths.ConfigFile!;
        await _scenario.SeedAsync(path, ServiceConfigData.DisabledAsString);
        _probe.ProbeAsync(Arg.Any<ServiceRegistration>(), Arg.Any<CancellationToken>())
            .Returns(new ServiceProbeResult(ServiceState.Ready, Version, TimedOut: false, Compatible: true));
        var ensurer = new ServiceEnsurer(_scenario.Environment, _scenario.FileSystem, _probe, _spawner,
            Substitute.For<IServicePtyHandoff>(), Substitute.For<IServiceProcessControl>(), _scenario.Time,
            new ExecutableResolver(ExecutableSearchEnvironment.ForCurrentProcess()), ServiceTiming.Default);

        var failure = await Assert.That(async () => await ensurer.EnsureAsync(options, CancellationToken.None)).Throws<OpenCodeServerException>();
        await Assert.That(failure!.Message).Contains(path);
        await Assert.That(_probe.ReceivedCalls()).IsEmpty();
        await Assert.That(_spawner.ReceivedCalls()).IsEmpty();
    }
}
