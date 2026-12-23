namespace OpenCode.Sdk.Machines;

/// <summary>Describes one file or folder of a machine.</summary>
public sealed record MachineFileInfo
{
    /// <summary>Gets whether the path is a folder.</summary>
    public bool IsDirectory { get; init; }

    /// <summary>Gets the size in bytes, which is not negative; a folder has 0.</summary>
    public long Size { get; init; }

    /// <summary>Gets the time of the last change, or <see langword="null"/> when it is not known.</summary>
    public DateTimeOffset? LastModified { get; init; }
}
