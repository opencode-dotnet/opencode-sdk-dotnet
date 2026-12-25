namespace OpenCode.Sdk.Tools.Generator.Binding.Models;

internal sealed record EnumValuePlan
{
    public required string Name { get; init; }

    public required string WireValue { get; init; }

    /// <summary>Gets the id the value carries when it names an experimental event and its enum is stable.</summary>
    public string? ExperimentalDiagnostic { get; init; }
}
