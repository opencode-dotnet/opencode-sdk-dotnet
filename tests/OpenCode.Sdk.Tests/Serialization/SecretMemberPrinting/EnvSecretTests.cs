using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// The secret-set request prints its value masked, with its name, scope and project visible, and
/// keeps the value on the wire unchanged.
/// </summary>
public sealed class EnvSecretTests
{
    [Test]
    public async Task ExperimentalSecretSetRequest_Should_Mask_The_Value()
    {
        var request = new ExperimentalSecretSetRequest
        {
            Name = EnvSecretWireData.Name,
            Value = EnvSecretWireData.SecretValue,
            Scope = EnvSecretScope.Project,
            ProjectId = EnvSecretWireData.ProjectId,
        };
        var printed = request.ToString();

        await Assert.That(printed).IsEqualTo(
            "ExperimentalSecretSetRequest { Name = SYNTHETIC_API_KEY, Value = [REDACTED], Scope = project, ProjectId = prj_synthetic }");
        await Assert.That(printed).DoesNotContain(EnvSecretWireData.SecretValue);
    }

    [Test]
    public async Task ExperimentalSecretSetRequest_Should_Keep_The_Value_On_The_Wire()
    {
        var request = JsonSerializer.Deserialize(EnvSecretWireData.Request, OpenCodeJsonContext.Default.ExperimentalSecretSetRequest)!;

        await Assert.That(request.Value).IsEqualTo(EnvSecretWireData.SecretValue);
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(request, OpenCodeJsonContext.Default.ExperimentalSecretSetRequest));
        await Assert.That(written.RootElement.GetProperty("value").GetString()).IsEqualTo(EnvSecretWireData.SecretValue);
    }
}
