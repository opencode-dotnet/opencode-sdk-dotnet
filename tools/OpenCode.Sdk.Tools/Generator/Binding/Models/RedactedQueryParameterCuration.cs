using System.Text.Json.Serialization;

namespace OpenCode.Sdk.Tools.Generator.Binding.Models;

/// <summary>
/// Masks one query parameter's value in its generated request record's printed form (ADR-0028).
/// The reason says what the value is.
/// </summary>
internal sealed record RedactedQueryParameterCuration : IReasonedRow
{
    /// <summary>Gets the operation the query parameter belongs to.</summary>
    [JsonPropertyName("operationId")] public required string OperationId { get; init; }

    /// <summary>Gets the query parameter's wire name.</summary>
    [JsonPropertyName("parameter")] public required string Parameter { get; init; }

    [JsonPropertyName("reason")] public required string Reason { get; init; }
}
