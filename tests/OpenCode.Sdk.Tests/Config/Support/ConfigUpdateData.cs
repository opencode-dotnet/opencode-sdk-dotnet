namespace OpenCode.Sdk.Tests.Config.Support;

/// <summary>Expected request bodies for the experimental config update.</summary>
internal static class ConfigUpdateData
{
    public const string EmptyObject = "{}";

    public const string NullShell = "{\"shell\":null}";

    public const string PwshShell = "{\"shell\":\"pwsh\"}";
}
