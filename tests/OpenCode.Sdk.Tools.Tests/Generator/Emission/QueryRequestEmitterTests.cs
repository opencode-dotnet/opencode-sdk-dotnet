using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission;

public sealed class QueryRequestEmitterTests
{
    [Test]
    public async Task Emit_Should_Render_The_Query_Request_Records()
    {
        var sources = QueryRequestEmitter.Emit(EmitterPlanFixture.Create().Clients, EmitterPlanFixture.Create().Namespaces);

        await Verify(EmitterSnapshot.Create(sources));
    }

    /// <summary>A flagged query property prints masked through an override that keeps every declared member in order.</summary>
    [Test]
    public async Task Emit_Should_Override_ToString_Only_On_A_Record_With_A_Redacted_Property()
    {
        const string path = "Widgets/WidgetListRequest.cs";
        var plan = EmitterPlanFixture.Create();

        var masked = QueryRequestEmitter.Emit(Redact(plan.Clients, "WidgetListRequest", "cursor"), plan.Namespaces);
        var plain = QueryRequestEmitter.Emit(plan.Clients, plan.Namespaces);

        var record = EmitterSnapshot.Content(masked, path);
        await Assert.That(record).Contains("using OpenCode.Sdk.Internal;");
        await Assert.That(record).Contains(
            "public override string ToString() => RecordPrinter.Format(nameof(WidgetListRequest), (\"Query\", Query), (\"Mode\", Mode), (\"FallbackMode\", FallbackMode), (\"Limit\", Limit), (\"Order\", Order), (\"Cursor\", RecordPrinter.Redact(Cursor)), (\"Enabled\", Enabled), (\"ParentId\", ParentId), (\"Location\", Location));");
        await Assert.That(EmitterSnapshot.Content(plain, path)).DoesNotContain("ToString");
    }

    /// <summary>The mask binds whatever kind the parameter has: a ticket retyped to a boolean prints the marker, and nothing when unset.</summary>
    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Print_A_Retyped_Ticket_Masked()
    {
        var document = await BindingTestHost.IngestAsync(TicketQueryScenario());
        var plan = new BindingTestHost().Bind(document, Selection("widget.list"), TicketQueryCuration(keepTicketStringRow: false));
        var assembly = await GeneratedSourceCompiler.CompileAndLoadWithSdkCoreAsync(SourceEmitter.Emit(plan));
        var requestType = assembly.GetType("OpenCode.Sdk.WidgetListRequest", throwOnError: true)!;
        var request = Activator.CreateInstance(requestType) ?? throw new InvalidOperationException("WidgetListRequest constructed null.");
        var ticket = requestType.GetProperty("Ticket")!;
        requestType.GetProperty("Path")!.SetValue(request, "docs/a.txt");

        ticket.SetValue(request, false);
        await Assert.That((bool?)ticket.GetValue(request)).IsFalse();
        await Assert.That(request.ToString()).IsEqualTo("WidgetListRequest { Path = docs/a.txt, Ticket = [REDACTED] }");
        ticket.SetValue(request, null);
        await Assert.That((bool?)ticket.GetValue(request)).IsNull();
        await Assert.That(request.ToString()).IsEqualTo("WidgetListRequest { Path = docs/a.txt, Ticket =  }");
    }

    private static IReadOnlyList<ClientPlan> Redact(IReadOnlyList<ClientPlan> clients, string typeName, string wireName) =>
    [
        .. clients.Select(client => client with
        {
            Operations =
            [
                .. client.Operations.Select(operation => operation.QueryRequest is { } query && query.TypeName == typeName
                    ? operation with
                    {
                        QueryRequest = query with
                        {
                            Properties = [.. query.Properties.Select(property => property.WireName == wireName ? property with { IsRedacted = true } : property)],
                        },
                    }
                    : operation),
            ],
        }),
    ];
}
