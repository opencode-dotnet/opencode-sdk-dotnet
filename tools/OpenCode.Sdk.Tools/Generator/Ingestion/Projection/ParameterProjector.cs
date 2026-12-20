using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;
using OpenCode.Sdk.Tools.Generator.Ingestion.Walls;

namespace OpenCode.Sdk.Tools.Generator.Ingestion.Projection;

internal sealed class ParameterProjector
{
    private readonly SchemaProjector _schemaProjector;

    public ParameterProjector(SchemaProjector schemaProjector)
    {
        _schemaProjector = schemaProjector ?? throw new ArgumentNullException(nameof(schemaProjector));
    }

    public IReadOnlyList<SpecParameter> Project(OpenApiOperation operation, JsonObject rawOperation, string root, ProjectionState state)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(rawOperation);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(state);

        if (operation.Parameters is not { } parameters)
        {
            return Array.AsReadOnly(Array.Empty<SpecParameter>());
        }

        if (rawOperation["parameters"] is not JsonArray rawParameters || rawParameters.Count != parameters.Count)
        {
            state.Errors.Add(root, "raw operation parameters did not match the typed operation");
            return Array.AsReadOnly(Array.Empty<SpecParameter>());
        }

        var projected = new List<SpecParameter>(parameters.Count);
        var identities = new HashSet<(string Name, ParameterLocation Location)>();
        for (var index = 0; index < parameters.Count; index++)
        {
            var pointer = GraphKeyBuilder.Append(GraphKeyBuilder.Append(string.Empty, "parameters"), index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var location = string.Concat(root, pointer);
            if (rawParameters[index] is not JsonObject rawParameter)
            {
                state.Errors.Add(location, "raw parameter was not an object");
                continue;
            }

            var parameter = parameters[index];
            var errorCount = state.Errors.Count;
            var isDeepObject = ParameterWallPolicy.Check(parameter, rawParameter, location, state.Errors);
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                state.Errors.Add(location, "parameter name is required");
            }

            if (parameter.In is not ParameterLocation.Path and not ParameterLocation.Query and not ParameterLocation.Header)
            {
                continue;
            }

            if (!identities.Add((parameter.Name ?? string.Empty, parameter.In.Value)))
            {
                state.Errors.Add(location, $"duplicate parameter '{parameter.Name}' in '{parameter.In.Value.ToString().ToLowerInvariant()}'");
            }

            var schema = ProjectSchema(parameter, root, pointer, state);
            if (schema is null || state.Errors.Count != errorCount)
            {
                continue;
            }

            projected.Add(new SpecParameter
            {
                Name = parameter.Name!,
                Location = parameter.In.Value switch
                {
                    ParameterLocation.Path => SpecParameterLocation.Path,
                    ParameterLocation.Query => SpecParameterLocation.Query,
                    ParameterLocation.Header => SpecParameterLocation.Header,
                    ParameterLocation.Cookie or ParameterLocation.QueryString =>
                        throw new InvalidOperationException($"Unreachable parameter location '{parameter.In}'."),
                    _ => throw new InvalidOperationException($"Unreachable parameter location '{parameter.In}'."),
                },
                Schema = schema,
                Description = parameter.Description,
                IsRequired = parameter.Required,
                IsDeepObject = isDeepObject,
            });
        }

        return Array.AsReadOnly([.. projected]);
    }

    /// <summary>
    /// Projects a parameter's own schema at its pointer. A query literal the enum policy admits is registered
    /// there as an enum, at the key an inline query enum of several values gets.
    /// </summary>
    private SchemaNode? ProjectSchema(IOpenApiParameter parameter, string root, string pointer, ProjectionState state)
    {
        if (parameter.Schema is not { } declared)
        {
            state.Errors.Add(string.Concat(root, pointer), "parameter schema is required");
            return null;
        }

        var schemaPointer = GraphKeyBuilder.Append(pointer, "schema");
        var schema = _schemaProjector.Project(declared, root, schemaPointer, state);
        return QueryLiteralEnumPolicy.ToEnum(parameter, schema) is { } promoted
            ? state.Register(promoted, root, schemaPointer, string.Concat(root, schemaPointer))
            : schema;
    }
}
