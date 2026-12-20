using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Support;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;

/// <summary>
/// The widget list at <c>/api/widget</c> with the caller's parameters, its <c>WidgetInfo</c> success and its
/// <c>WidgetBadRequestError</c> 400 error, bound for the Widgets client and emitted. The error response gives
/// the emitted surface the error type the SDK core compiles against.
/// </summary>
internal static class WidgetListEmissionScenario
{
    public static async Task<IReadOnlyList<GeneratedSource>> EmitAsync(Action<OperationBuilder> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var document = await BindingTestHost.IngestAsync(SpecScenario.Define(spec => spec
            .WithObject("WidgetInfo", SchemaPresets.RequiredId)
            .WithTaggedError("WidgetBadRequestError", "WidgetBadRequestError")
            .WithOperation("widget.list", path: "/api/widget", configure: operation =>
            {
                parameters(operation);
                _ = operation.Response(200, "application/json", static schema => schema.Ref("WidgetInfo"))
                    .Response(400, "application/json", static schema => schema.Ref("WidgetBadRequestError"));
            })));
        var plan = new BindingTestHost().Bind(document, Selection("widget.list"),
            Curation(Groups("widget", ClientGroup(clientName: "Widgets", handleName: null, handleParameter: null))));
        return SourceEmitter.Emit(plan);
    }
}
