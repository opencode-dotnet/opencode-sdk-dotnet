namespace OpenCode.Sdk.Tools.Generator.Binding.Models;

/// <summary>
/// Classifies one query parameter that the pinned document projects as a plain string, and that
/// stays a string by design: free text, an identifier, a path, an opaque token. Every plain-string
/// query parameter carries either this row or a <see cref="QueryParameterTypeCuration"/> row, so a
/// refresh that adds one stops until someone decides which it is.
/// </summary>
internal sealed record StringQueryParameterCuration : QueryParameterCurationRow;
