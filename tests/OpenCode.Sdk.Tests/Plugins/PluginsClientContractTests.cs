using System.Net;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Plugins.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Plugins;

public sealed class PluginsClientContractTests
{
    [Test]
    public async Task GetGuiAsync_Should_Send_Only_The_Id_When_Include_And_Revision_Are_Unset()
    {
        using var scenario = ContractScenario.Responding(
            HttpStatusCode.OK, WireBodyData.LocationEnvelope(PluginGuiData.BaseBundle));

        _ = await scenario.Client.Plugins.GetGuiAsync(new PluginGuiRequest { Id = PluginGuiData.PluginId });

        await Assert.That(scenario.Requests.Single().RequestUri!.AbsoluteUri).IsEqualTo(PluginGuiData.IdOnlyUri);
    }

    [Test]
    public async Task GetGuiAsync_Should_Send_Include_Files_And_The_Revision_As_Given()
    {
        using var scenario = ContractScenario.Responding(
            HttpStatusCode.OK, WireBodyData.LocationEnvelope(PluginGuiData.BaseBundle));

        _ = await scenario.Client.Plugins.GetGuiAsync(new PluginGuiRequest
        {
            Id = PluginGuiData.PluginId,
            Include = PluginGuiRequestInclude.Files,
            Revision = PluginGuiData.Revision,
        });

        await Assert.That(scenario.Requests.Single().RequestUri!.AbsoluteUri).IsEqualTo(PluginGuiData.FilesUri);
    }

    [Test]
    public async Task GetGuiAsync_Should_Keep_The_Files_In_The_Order_Received()
    {
        var bundle = new FixtureLoader().LoadJson(PluginGuiData.UnsortedFilesFixture);
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, WireBodyData.LocationEnvelope(bundle));

        var response = await scenario.Client.Plugins.GetGuiAsync(new PluginGuiRequest
        {
            Id = PluginGuiData.PluginId,
            Include = PluginGuiRequestInclude.Files,
        });

        var files = response.Gui.Files!;
        await Assert.That(files.Count).IsEqualTo(3);
        await Assert.That(files[0].Path).IsEqualTo(PluginGuiData.FirstPath);
        await Assert.That(files[0].Content).IsEqualTo(PluginGuiData.FirstContent);
        await Assert.That(files[1].Path).IsEqualTo(PluginGuiData.SecondPath);
        await Assert.That(files[1].Content).IsEqualTo(PluginGuiData.SecondContent);
        await Assert.That(files[2].Path).IsEqualTo(PluginGuiData.ThirdPath);
        await Assert.That(files[2].Content).IsEqualTo(PluginGuiData.ThirdContent);
        await Assert.That(response.Gui.FilesError).IsNull();
    }

    [Test]
    [Arguments(PluginGuiData.BaseBundle, null)]
    [Arguments(PluginGuiData.FilesErrorBundle, PluginGuiData.FolderLimitError)]
    public async Task GetGuiAsync_Should_Leave_The_Files_Null_When_The_Bundle_Carries_None(
        string bundle, string? filesError)
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, WireBodyData.LocationEnvelope(bundle));

        var response = await scenario.Client.Plugins.GetGuiAsync(new PluginGuiRequest
        {
            Id = PluginGuiData.PluginId,
            Include = PluginGuiRequestInclude.Files,
        });

        await Assert.That(response.Gui.Files).IsNull();
        await Assert.That(response.Gui.FilesError).IsEqualTo(filesError);
    }

    [Test]
    public async Task GetGuiAsync_Should_Return_An_Empty_List_For_An_Empty_Files_Array()
    {
        using var scenario = ContractScenario.Responding(
            HttpStatusCode.OK, WireBodyData.LocationEnvelope(PluginGuiData.EmptyFilesBundle));

        var response = await scenario.Client.Plugins.GetGuiAsync(new PluginGuiRequest
        {
            Id = PluginGuiData.PluginId,
            Include = PluginGuiRequestInclude.Files,
        });

        await Assert.That(response.Gui.Files).IsNotNull();
        await Assert.That(response.Gui.Files!.Count).IsEqualTo(0);
        await Assert.That(response.Gui.FilesError).IsNull();
    }
}
