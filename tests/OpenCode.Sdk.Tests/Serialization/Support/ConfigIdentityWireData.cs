namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>Wire bodies for known and unknown configuration identities.</summary>
internal static class ConfigIdentityWireData
{
    public const string ClientSecret = "oidc-synthetic-secret";

    public const string UnknownSentinel = "future-synthetic-secret";

    public const string Oidc =
        "{\"type\":\"oidc\",\"name\":\"Acme\",\"issuer\":\"https://id.test\",\"client_id\":\"app\",\"client_secret\":\"" + ClientSecret + "\"}";

    public const string Unknown = "{\"type\":\"future\",\"credential\":\"" + UnknownSentinel + "\"}";
}
