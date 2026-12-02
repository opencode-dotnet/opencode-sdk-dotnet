using System.Text;
using NSubstitute;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Registration;
using OpenCode.Sdk.Tests.Hosting.BackgroundService.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Config;

public sealed class ServiceConfigStoreTests
{
    [Test]
    public async Task ReadAsync_Should_Refuse_An_Unreadable_File_After_Copying_The_Donor()
    {
        var scenario = new ServiceConfigScenario("beta");
        var initial = await scenario.SeedDonorAsync("all-members");
        var path = scenario.Paths.ConfigFile!;
        scenario.FileSystem.TryReadAllBytesAsync(path, Arg.Any<CancellationToken>()).Returns((byte[]?)null);
        scenario.ClearCalls();

        var result = await scenario.Store.ReadAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(result.RefusedPath).IsEqualTo(path);
        await Assert.That(await scenario.ReadTextAsync(path)).IsEqualTo(initial);
    }

    [Test]
    public async Task ReadOrRefuseAsync_Should_Leave_A_Double_Bom_Donor_Uncopied_Without_Refusing()
    {
        var scenario = new ServiceConfigScenario("beta");
        var donor = scenario.Paths.LegacyConfigFile!;
        var bytes = ServiceConfigWriteData.DoubleBomDonor;
        await scenario.SeedAsync(donor, bytes);
        scenario.ClearCalls();
        var inventory = scenario.Inventory();

        var document = await scenario.Store.ReadOrRefuseAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(document.MemberNames).IsEmpty();
        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(scenario.Paths.ConfigFile!, CancellationToken.None)).IsNull();
        await AssertDonorUnchangedAsync(scenario, bytes, inventory);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ReadOrRefuseAsync_Should_Copy_A_Donor_With_Invalid_Utf8_In_A_String_As_Decoded_Text(bool environment)
    {
        var scenario = new ServiceConfigScenario("beta");
        var donor = scenario.Paths.LegacyConfigFile!;
        var bytes = environment ? ServiceConfigWriteData.InvalidEnvironmentValue : ServiceConfigWriteData.InvalidHostname;
        await scenario.SeedAsync(donor, bytes);
        scenario.ClearCalls();

        var document = await scenario.Store.ReadOrRefuseAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(scenario.Paths.ConfigFile!, CancellationToken.None))
            .IsEquivalentTo(Encoding.UTF8.GetBytes(environment
                ? ServiceConfigWriteData.DecodedEnvironmentValue : ServiceConfigWriteData.DecodedHostname), CollectionOrdering.Matching);
        await Assert.That(document.Hostname).IsEqualTo(environment ? null : "\uFFFD");
        if (environment)
        {
            await Assert.That(document.Environment).IsNotNull();
            await Assert.That(document.Environment).IsEquivalentTo([new KeyValuePair<string, string>("A", "\uFFFD")], CollectionOrdering.Matching);
        }
        else
        {
            await Assert.That(document.Environment).IsNull();
        }
        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(donor, CancellationToken.None))
            .IsEquivalentTo(bytes, CollectionOrdering.Matching);
        await Assert.That(scenario.Calls).IsEquivalentTo(scenario.MigrationCalls, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReadOrRefuseAsync_Should_Refuse_Donor_Names_That_Collide_After_Decoding_Before_Copying()
    {
        var scenario = new ServiceConfigScenario("beta");
        var donor = scenario.Paths.LegacyConfigFile!;
        var bytes = ServiceConfigWriteData.CollidingDonorNames;
        await scenario.SeedAsync(donor, bytes);
        scenario.ClearCalls();
        var inventory = scenario.Inventory();

        var failure = await Assert.That(async () =>
            await scenario.Store.ReadOrRefuseAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None))
            .Throws<OpenCodeServerException>();

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure.Message).Contains(donor);
        await AssertDonorUnchangedAsync(scenario, bytes, inventory);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ReadOrRefuseAsync_Should_Copy_A_Current_Donor_As_Decoded_Text_And_Return_Its_Password(bool bom)
    {
        var scenario = new ServiceConfigScenario("beta");
        var initial = scenario.Initial("all-members")!;
        var bytes = Encoding.UTF8.GetBytes(initial);
        if (bom)
        {
            bytes = [0xef, 0xbb, 0xbf, .. bytes];
        }
        await scenario.SeedAsync(scenario.Paths.LegacyConfigFile!, bytes);
        scenario.ClearCalls();

        var password = await new ServiceConfigEditor(scenario.Store, scenario.StopAsync).GetOrCreatePasswordAsync(scenario.Options, CancellationToken.None);

        await Assert.That(password).IsEqualTo("stored-password");
        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(scenario.Paths.ConfigFile!, CancellationToken.None))
            .IsEquivalentTo(Encoding.UTF8.GetBytes(initial), CollectionOrdering.Matching);
        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(scenario.Paths.LegacyConfigFile!, CancellationToken.None))
            .IsEquivalentTo(bytes, CollectionOrdering.Matching);
        await Assert.That(scenario.Calls).IsEquivalentTo(scenario.MigrationCalls, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("repeated-member")]
    [Arguments("surrogate-route")]
    public async Task ReadOrRefuseAsync_Should_Refuse_A_Q2a_Donor_Before_Copying(string name)
    {
        var scenario = new ServiceConfigScenario("beta");
        var initial = await scenario.SeedDonorAsync(name);
        scenario.ClearCalls();
        var inventory = scenario.Inventory();
        var error = await Assert.That(async () =>
            await new ServiceConfigEditor(scenario.Store, scenario.StopAsync).GetOrCreatePasswordAsync(scenario.Options, CancellationToken.None))
            .Throws<OpenCodeServerException>();
        await Assert.That(error).IsNotNull();
        await Assert.That(error.Message).Contains(scenario.Paths.LegacyConfigFile!);
        await scenario.AssertUnchangedAsync(scenario.Paths.LegacyConfigFile!, initial, inventory);
        await AssertDonorCallsAsync(scenario.Calls, scenario.Paths);
    }

    [Test]
    public async Task ReadOrRefuseAsync_Should_Not_Copy_A_Donor_Over_An_Unreadable_Current_File_Before_A_Password_Write()
    {
        var scenario = new ServiceConfigScenario("beta");
        await scenario.SeedAsync(scenario.Paths.ConfigFile!, scenario.Initial("unknown-member")!);
        var initial = await scenario.SeedDonorAsync("all-members");
        scenario.FileSystem.TryReadAllBytesAsync(scenario.Paths.ConfigFile!, Arg.Any<CancellationToken>()).Returns((byte[]?)null);
        scenario.ClearCalls();
        var failure = await Assert.That(async () => await scenario.Editor.GetOrCreatePasswordAsync(scenario.Options, CancellationToken.None))
            .Throws<OpenCodeServerException>();
        await Assert.That(failure!.Message).Contains(scenario.Paths.ConfigFile!);
        await Assert.That(await scenario.ReadTextAsync(scenario.Paths.ConfigFile!)).IsEqualTo(scenario.Initial("unknown-member"));
        await Assert.That(await scenario.ReadTextAsync(scenario.Paths.LegacyConfigFile!)).IsEqualTo(initial);
        await Assert.That(scenario.Calls).IsEquivalentTo([
            "TryReadAllBytesAsync:" + scenario.Paths.ConfigFile, "Exists:" + scenario.Paths.ConfigFile], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("valid")]
    [Arguments("unreadable")]
    [Arguments("undecodable")]
    public async Task ReadAsync_Should_Not_Read_The_Donor_When_The_Config_Is_Present(string shape)
    {
        var scenario = new ServiceConfigScenario("beta");
        var current = shape == "undecodable" ? ServiceConfigData.DisabledAsString : scenario.Initial("unknown-member")!;
        await scenario.SeedAsync(scenario.Paths.ConfigFile!, current);
        await scenario.SeedAsync(scenario.Paths.LegacyConfigFile!, scenario.Initial("all-members")!);
        if (shape == "unreadable")
        {
            scenario.FileSystem.TryReadAllBytesAsync(scenario.Paths.ConfigFile!, Arg.Any<CancellationToken>()).Returns((byte[]?)null);
        }

        scenario.ClearCalls();
        var inventory = scenario.Inventory();
        var result = await scenario.Store.ReadAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(result.RefusedPath).IsEqualTo(shape == "valid" ? null : scenario.Paths.ConfigFile);
        await Assert.That(result.Document?.Port).IsEqualTo(shape == "valid" ? 4096 : null);
        string[] calls = shape == "unreadable"
            ? ["TryReadAllBytesAsync:" + scenario.Paths.ConfigFile, "Exists:" + scenario.Paths.ConfigFile]
            : ["TryReadAllBytesAsync:" + scenario.Paths.ConfigFile];
        await Assert.That(scenario.Calls).IsEquivalentTo(calls, CollectionOrdering.Matching);
        await scenario.AssertUnchangedAsync(scenario.Paths.ConfigFile!, current, inventory);
    }

    [Test]
    [Arguments("legacy-on")]
    [Arguments("legacy-off")]
    public async Task ReadOrRefuseAsync_Should_Reject_A_Legacy_Shaped_Donor(string name)
    {
        var scenario = new ServiceConfigScenario("beta");
        var initial = await scenario.SeedDonorAsync(name);
        var inventory = scenario.Inventory();

        var document = await scenario.Store.ReadOrRefuseAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(document.Hostname).IsNull();
        await Assert.That(document.LegacyRemote).IsNull();
        await Assert.That(document.Environment).IsNull();
        await AssertDonorCallsAsync(scenario.Calls, scenario.Paths);
        await scenario.AssertUnchangedAsync(scenario.Paths.LegacyConfigFile!, initial, inventory);
    }

    [Test]
    public async Task ReadOrRefuseAsync_Should_Copy_A_Current_Donor_And_Return_Its_Settings()
    {
        var scenario = new ServiceConfigScenario("beta");
        var initial = await scenario.SeedDonorAsync("all-members");

        var document = await scenario.Store.ReadOrRefuseAsync(ServiceSelection.Snapshot(scenario.Options), CancellationToken.None);

        await Assert.That(document.Port).IsEqualTo(5123);
        await Assert.That(document.Environment!["B"]).IsEqualTo("two");
        await Assert.That(scenario.Calls).IsEquivalentTo(scenario.MigrationCalls, CollectionOrdering.Matching);
        await Assert.That(await scenario.ReadTextAsync(scenario.Paths.ConfigFile!)).IsEqualTo(initial);
        await Assert.That(await scenario.ReadTextAsync(scenario.Paths.LegacyConfigFile!)).IsEqualTo(initial);
    }

    private static async Task AssertDonorUnchangedAsync(ServiceConfigScenario scenario, byte[] bytes, IReadOnlyList<string> inventory)
    {
        await Assert.That(scenario.Inventory()).IsEquivalentTo(inventory, CollectionOrdering.Matching);
        await Assert.That(await scenario.Adapter.TryReadAllBytesAsync(scenario.Paths.LegacyConfigFile!, CancellationToken.None))
            .IsEquivalentTo(bytes, CollectionOrdering.Matching);
        await AssertDonorCallsAsync(scenario.Calls, scenario.Paths);
    }

    private static async Task AssertDonorCallsAsync(IReadOnlyList<string> calls, ServicePaths paths) =>
        await Assert.That(calls).IsEquivalentTo([
            "TryReadAllBytesAsync:" + paths.ConfigFile, "Exists:" + paths.ConfigFile,
            "TryReadAllBytesAsync:" + paths.LegacyConfigFile], CollectionOrdering.Matching);
}
