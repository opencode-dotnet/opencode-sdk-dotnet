namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>The OAuth complete request body in each state of its code: absent, null, empty and a synthetic sentinel.</summary>
internal static class IntegrationOAuthWireData
{
    public const string CodeSentinel = "oauth-synthetic-code";

    public const string AbsentCode = "{}";

    public const string NullCode = "{\"code\":null}";

    public const string EmptyCode = "{\"code\":\"\"}";

    public const string SetCode = "{\"code\":\"" + CodeSentinel + "\"}";
}
