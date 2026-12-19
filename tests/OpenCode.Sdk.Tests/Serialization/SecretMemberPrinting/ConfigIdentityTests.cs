using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// OIDC display masks the client secret and token selector; unknown identity display masks its
/// payload. The OIDC client secret and unknown payload survive a union wire round trip.
/// </summary>
public sealed class ConfigIdentityTests
{
    [Test]
    public async Task ConfigIdentityOidc_Should_Mask_The_Client_Secret_And_Token()
    {
        var identity = Identity() with { ClientSecret = ConfigIdentityWireData.ClientSecret, Token = ConfigIdentityToken.Access };
        var printed = identity.ToString();

        await Assert.That(printed).IsEqualTo(
            "ConfigIdentityOidc { Type = oidc, Name = Acme, Issuer = https://id.test, ClientId = app, ClientSecret = [REDACTED], Scope = , Token = [REDACTED], CallbackPort = , RedirectUri =  }");
        await Assert.That(printed).DoesNotContain(ConfigIdentityWireData.ClientSecret);
        await Assert.That(printed).DoesNotContain("access");
    }

    [Test]
    public async Task ConfigIdentityOidc_Should_Print_Absent_Members_Empty()
    {
        var identity = Identity();

        await Assert.That(identity.ToString()).IsEqualTo(
            "ConfigIdentityOidc { Type = oidc, Name = Acme, Issuer = https://id.test, ClientId = app, ClientSecret = , Scope = , Token = , CallbackPort = , RedirectUri =  }");
    }

    [Test]
    public async Task ConfigIdentityOidc_Should_Keep_The_Client_Secret_On_The_Wire()
    {
        var identity = JsonSerializer.Deserialize(ConfigIdentityWireData.Oidc, OpenCodeJsonContext.Default.IConfigInfoIdentities)!;

        await Assert.That(identity).IsTypeOf<ConfigIdentityOidc>();
        await Assert.That(((ConfigIdentityOidc)identity).ClientSecret).IsEqualTo(ConfigIdentityWireData.ClientSecret);
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(identity, OpenCodeJsonContext.Default.IConfigInfoIdentities));
        await Assert.That(written.RootElement.GetProperty("client_secret").GetString()).IsEqualTo(ConfigIdentityWireData.ClientSecret);
    }

    [Test]
    public async Task UnknownConfigInfoIdentities_Should_Print_Its_Marker_With_The_Payload_Masked()
    {
        var identity = JsonSerializer.Deserialize(ConfigIdentityWireData.Unknown, OpenCodeJsonContext.Default.IConfigInfoIdentities)!;

        await Assert.That(identity).IsTypeOf<UnknownConfigInfoIdentities>();
        await Assert.That(identity.ToString()).IsEqualTo("UnknownConfigInfoIdentities { Type = future, Payload = [REDACTED] }");
        await Assert.That(identity.ToString()).DoesNotContain(ConfigIdentityWireData.UnknownSentinel);
        await Assert.That(((UnknownConfigInfoIdentities)identity).Payload.GetProperty("credential").GetString())
            .IsEqualTo(ConfigIdentityWireData.UnknownSentinel);
        using var expected = JsonDocument.Parse(ConfigIdentityWireData.Unknown);
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(identity, OpenCodeJsonContext.Default.IConfigInfoIdentities));
        await Assert.That(written.RootElement).IsEqualTo(expected.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals));
    }

    private static ConfigIdentityOidc Identity() => new() { Name = "Acme", Issuer = "https://id.test", ClientId = "app" };
}
