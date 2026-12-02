namespace OpenCode.Sdk.Internal;

/// <summary>A decoded document, a refused path, or absence when both are null.</summary>
/// <param name="Document">The readable, possibly repaired configuration.</param>
/// <param name="RefusedPath">The unreadable or undecodable current config, or a donor the CLI may copy but the SDK cannot decode.</param>
internal sealed record ServiceConfigReadResult(ServiceConfigDocument? Document, string? RefusedPath)
{
    /// <summary>No current config is available after considering migration.</summary>
    internal static ServiceConfigReadResult Absent { get; } = new(null, null);
}
