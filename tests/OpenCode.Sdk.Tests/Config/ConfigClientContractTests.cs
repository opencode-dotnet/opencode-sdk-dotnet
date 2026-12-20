using System.Net;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Config.Support;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Config;

public sealed class ConfigClientContractTests
{
    private static readonly Uri ConfigUri = new("http://localhost:4096/api/experimental/config");

    [Test]
    public async Task GetShellsAsync_Should_Return_The_Bare_Typed_List()
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, new FixtureLoader().LoadJson("Config.shells.json"));

        var response = await scenario.Client.Config.GetShellsAsync();

        await Assert.That(response.Status).IsEqualTo(200);
        await Assert.That(response.Shells.Count).IsEqualTo(2);
        await Assert.That(response.Shells[0].Name).IsEqualTo("zsh");
        await Assert.That(response.Shells[0].Path).IsEqualTo("/bin/zsh");
        await Assert.That(response.Shells[0].Acceptable).IsTrue();
        await Assert.That(response.Shells[1].Acceptable).IsFalse();
        var request = scenario.Requests.Single();
        await Assert.That(request.Method).IsEqualTo(HttpMethod.Get);
        await Assert.That(request.RequestUri).IsEqualTo(new Uri("http://localhost:4096/api/config/shell"));
    }

    [Test]
    [Arguments("pwsh", ConfigUpdateData.PwshShell)]
    [Arguments(null, ConfigUpdateData.NullShell)]
    public async Task UpdateConfigAsync_Should_Send_A_Typed_Shell_Value_Or_A_Typed_Null(string? shell, string body)
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.NoContent, string.Empty);

        var response = await scenario.Client.Experimental.UpdateConfigAsync(
            new ExperimentalConfigUpdateRequest { Shell = shell, });

        await Assert.That(response.Status).IsEqualTo(204);
        await Assert.That(response.IsError).IsFalse();
        var request = scenario.Requests.Single();
        await Assert.That(request.Method.Method).IsEqualTo("PATCH");
        await Assert.That(request.RequestUri).IsEqualTo(ConfigUri);
        await Assert.That(request.Body).IsEqualTo(body);
    }

    [Test]
    public async Task UpdateConfigAsync_Should_Send_An_Empty_Json_Object_When_The_Request_Is_Omitted_Or_Null()
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.NoContent, string.Empty);
        var experimental = scenario.Client.Experimental;

        ExperimentalConfigUpdateResponse[] responses =
        [
            await experimental.UpdateConfigAsync(),
            await experimental.UpdateConfigAsync(null),
        ];

        await AssertSucceededAsync(responses, scenario, [ConfigUpdateData.EmptyObject, ConfigUpdateData.EmptyObject]);
        await Assert.That(scenario.Requests.Select(static request => request.ContentType))
            .IsEquivalentTo((string?[])["application/json", "application/json"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task UpdateConfigAsync_Should_Omit_Or_Null_The_Shell_For_Each_Untyped_Spelling()
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.NoContent, string.Empty);
        var experimental = scenario.Client.Experimental;

        ExperimentalConfigUpdateResponse[] responses =
        [
            await experimental.UpdateConfigAsync(new ExperimentalConfigUpdateRequest { Shell = default, }),
            await experimental.UpdateConfigAsync(new ExperimentalConfigUpdateRequest { Shell = Optional<string?>.Null, }),
            await experimental.UpdateConfigAsync(new ExperimentalConfigUpdateRequest { Shell = null, }),
        ];

        await AssertSucceededAsync(
            responses, scenario, [ConfigUpdateData.EmptyObject, ConfigUpdateData.NullShell, ConfigUpdateData.NullShell]);
    }

    private static async Task AssertSucceededAsync(
        ExperimentalConfigUpdateResponse[] responses, ContractScenario scenario, string?[] bodies)
    {
        await Assert.That(responses.Select(static response => response.Status))
            .IsEquivalentTo(Enumerable.Repeat(204, bodies.Length), CollectionOrdering.Matching);
        await Assert.That(responses.Select(static response => response.IsError))
            .IsEquivalentTo(Enumerable.Repeat(false, bodies.Length), CollectionOrdering.Matching);
        await Assert.That(scenario.Requests.Count).IsEqualTo(bodies.Length);
        await Assert.That(scenario.Requests.Select(static request => request.Method.Method))
            .IsEquivalentTo(Enumerable.Repeat("PATCH", bodies.Length), CollectionOrdering.Matching);
        await Assert.That(scenario.Requests.Select(static request => request.RequestUri))
            .IsEquivalentTo(Enumerable.Repeat<Uri?>(ConfigUri, bodies.Length), CollectionOrdering.Matching);
        await Assert.That(scenario.Requests.Select(static request => request.Body))
            .IsEquivalentTo(bodies, CollectionOrdering.Matching);
    }
}
