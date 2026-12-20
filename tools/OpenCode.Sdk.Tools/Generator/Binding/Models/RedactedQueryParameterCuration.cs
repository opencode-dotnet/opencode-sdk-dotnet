namespace OpenCode.Sdk.Tools.Generator.Binding.Models;

/// <summary>
/// Masks one query parameter's value in its generated request record's printed form (ADR-0028).
/// The reason says what the value is.
/// </summary>
internal sealed record RedactedQueryParameterCuration : QueryParameterCurationRow;
