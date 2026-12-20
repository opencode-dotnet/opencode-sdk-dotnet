using Microsoft.OpenApi;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;

namespace OpenCode.Sdk.Tools.Generator.Ingestion.Projection;

/// <summary>
/// Promotes the inline, unformatted one-value string enum a query parameter declares as its own schema, so the
/// generated enum keeps the one spelling upstream declares (<c>include?: "files"</c>).
/// </summary>
internal static class QueryLiteralEnumPolicy
{
    /// <summary>
    /// The enum a query parameter's projected one-value string literal stands for, or null. The declared
    /// schema must itself be <c>type: string</c>, because a union of one branch also projects to a bare
    /// literal and does not qualify. A const or a format keeps the literal.
    /// </summary>
    public static EnumNode? ToEnum(IOpenApiParameter parameter, SchemaNode? projected) =>
        parameter is { In: ParameterLocation.Query, Schema: OpenApiSchema { Type: JsonSchemaType.String } }
        && projected is LiteralNode { Dialect: LiteralDialect.SingleValueEnum, Format: null } literal
            ? new EnumNode { Description = literal.Description, Values = [literal.Value] }
            : null;
}
