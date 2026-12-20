using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission;

public sealed class QueryRequestEmitterTests
{
    private const string WidgetListRequestPath = "Widgets/WidgetListRequest.cs";
    private const string InternalUsing = "using OpenCode.Sdk.Internal;";
    private const string TicketProperty = "Ticket";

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
        var plan = EmitterPlanFixture.Create();

        var masked = QueryRequestEmitter.Emit(Redact(plan.Clients, "WidgetListRequest", "cursor"), plan.Namespaces);
        var plain = QueryRequestEmitter.Emit(plan.Clients, plan.Namespaces);

        var record = EmitterSnapshot.Content(masked, WidgetListRequestPath);
        await Assert.That(record).Contains(InternalUsing);
        await Assert.That(record).Contains(
            "public override string ToString() => RecordPrinter.Format(nameof(WidgetListRequest), (\"Query\", Query), (\"Mode\", Mode), (\"FallbackMode\", FallbackMode), (\"Limit\", Limit), (\"Order\", Order), (\"Cursor\", RecordPrinter.Redact(Cursor)), (\"Enabled\", Enabled), (\"ParentId\", ParentId), (\"Location\", Location));");
        await Assert.That(EmitterSnapshot.Content(plain, WidgetListRequestPath)).DoesNotContain("ToString");
    }

    /// <summary>The mask binds whatever kind the parameter has: a ticket retyped to a boolean prints the marker, and nothing when unset.</summary>
    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Print_A_Retyped_Ticket_Masked()
    {
        var (_, request) = await TicketRequestAsync(withRecordPrinter: false);
        var ticket = request.GetType().GetProperty(TicketProperty)!;

        ticket.SetValue(request, false);
        await Assert.That((bool?)ticket.GetValue(request)).IsFalse();
        await Assert.That(request.ToString()).IsEqualTo("WidgetListRequest { Path = docs/a.txt, Ticket = [REDACTED] }");
        ticket.SetValue(request, null);
        await Assert.That((bool?)ticket.GetValue(request)).IsNull();
        await Assert.That(request.ToString()).IsEqualTo("WidgetListRequest { Path = docs/a.txt, Ticket =  }");
    }

    /// <summary>A property named like the runtime printer neither rebinds the masked print nor moves the members around the masked one.</summary>
    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Print_A_Masked_Ticket_Between_Visible_Neighbours_When_A_Property_Is_Named_RecordPrinter()
    {
        var (sources, request) = await TicketRequestAsync(withRecordPrinter: true);
        request.GetType().GetProperty(TicketProperty)!.SetValue(request, false);
        request.GetType().GetProperty("RecordPrinter")!.SetValue(request, "p");

        await Assert.That(request.ToString()).IsEqualTo("WidgetListRequest { Path = docs/a.txt, Ticket = [REDACTED], RecordPrinter = p }");
        var record = EmitterSnapshot.Content(sources, WidgetListRequestPath);
        await Assert.That(record).Contains(
            "global::OpenCode.Sdk.Internal.RecordPrinter.Format(nameof(WidgetListRequest), (\"Path\", Path), (\"Ticket\", global::OpenCode.Sdk.Internal.RecordPrinter.Redact(Ticket)), (\"RecordPrinter\", RecordPrinter));");
        await Assert.That(record).DoesNotContain(InternalUsing);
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

    /// <summary>The ticket scenario's request record: bound, emitted, compiled with the SDK core, and constructed with its path set.</summary>
    private static async Task<TicketRequestProbe> TicketRequestAsync(bool withRecordPrinter)
    {
        var document = await BindingTestHost.IngestAsync(TicketQueryScenario(withRecordPrinter));
        var plan = new BindingTestHost().Bind(document, Selection("widget.list"),
            TicketQueryCuration(keepTicketStringRow: false, withRecordPrinter));
        var sources = SourceEmitter.Emit(plan);
        var assembly = await GeneratedSourceCompiler.CompileAndLoadWithSdkCoreAsync(sources);
        var request = Activator.CreateInstance(assembly.GetType("OpenCode.Sdk.WidgetListRequest", throwOnError: true)!)
            ?? throw new InvalidOperationException("WidgetListRequest constructed null.");
        request.GetType().GetProperty("Path")!.SetValue(request, "docs/a.txt");
        return new TicketRequestProbe(sources, request);
    }

    /// <summary>The ticket scenario's emitted sources and its constructed request record.</summary>
    private sealed record TicketRequestProbe(IReadOnlyList<GeneratedSource> Sources, object Request);
}
