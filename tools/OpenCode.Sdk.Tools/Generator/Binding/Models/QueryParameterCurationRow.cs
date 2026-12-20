using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Tools.Generator.Binding.Models;

/// <summary>
/// A curation row keyed by an operation ID and a wire query parameter name, with its reason.
/// </summary>
internal abstract record QueryParameterCurationRow : IReasonedRow
{
    /// <summary>Gets the operation the query parameter belongs to.</summary>
    [JsonPropertyName("operationId")] public required string OperationId { get; init; }

    /// <summary>Gets the query parameter's wire name.</summary>
    [JsonPropertyName("parameter")] public required string Parameter { get; init; }

    [JsonPropertyName("reason")] public required string Reason { get; init; }
}
