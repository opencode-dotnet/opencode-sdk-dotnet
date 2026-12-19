namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>A secret-set request body whose value is a synthetic sentinel.</summary>
internal static class EnvSecretWireData
{
    public const string Name = "SYNTHETIC_API_KEY";

    public const string SecretValue = "env-synthetic-secret-value";

    public const string ProjectId = "prj_synthetic";

    public const string Request =
        "{\"name\":\"" + Name + "\",\"value\":\"" + SecretValue + "\",\"scope\":\"project\",\"projectID\":\"" + ProjectId + "\"}";
}
