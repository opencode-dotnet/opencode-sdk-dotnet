namespace OpenCode.Sdk.Machines;

/// <summary>Says what an application offers as a machine.</summary>
public sealed record MachineOptions
{
    /// <summary>Gets the files that the application lends.</summary>
    public required MachineFiles Files { get; init; }
}
