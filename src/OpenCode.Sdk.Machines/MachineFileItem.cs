namespace OpenCode.Sdk.Machines;

/// <summary>Names one entry of a machine's folder.</summary>
public sealed record MachineFileItem
{
    /// <summary>Gets the name without its folder.</summary>
    public required string Name { get; init; }

    /// <summary>Gets whether the entry is a folder.</summary>
    public bool IsDirectory { get; init; }
}
