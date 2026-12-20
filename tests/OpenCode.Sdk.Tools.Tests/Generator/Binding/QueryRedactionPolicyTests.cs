using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Binding;

/// <summary>
/// A reasoned redactedQueryParameters row, keyed by operation ID and wire parameter name, masks one
/// property of a standalone, non-derived query record in its printed form only. The bind refuses a
/// row that does not identify exactly one such emitted property.
/// </summary>
public sealed class QueryRedactionPolicyTests
{
    private const string MachineFileRead = "experimental.machine.file.read";
    private const string WidgetList = "widget.list";
    private const string Ticket = "ticket";
    private const string PathWireName = "path";
    private const string AbsentOperationProblem = "the operation no longer exists in the document; remove this row";
    private const string UnselectedOperationProblem = "curated operation is not selected by the current profile";
    private const string RidesBodyProblem = "the query parameter rides the request body model, whose printed form this row does not change";
    private const string ListRequestProblem = "the query record derives from ListRequest, whose printed form this row does not change";
    private const string RetiredStringProblem = "query parameter 'ticket' is no longer a plain string; remove this row";

    [Test]
    public async Task Bind_Should_Mask_Only_The_Named_Query_Property()
    {
        var plan = (await PinnedBindingAsync(MachineFileRead, Ticket))();

        var operations = plan.Clients.SelectMany(static client => client.Operations).ToArray();
        await Assert.That(operations.SelectMany(static operation => (operation.QueryRequest?.Properties ?? [])
                .Where(static property => property.IsRedacted)
                .Select(property => $"{operation.OperationId}:{property.WireName}")))
            .IsEquivalentTo([$"{MachineFileRead}:{Ticket}"], CollectionOrdering.Matching);
        await Assert.That(operations.Single(static operation => operation.OperationId == MachineFileRead).QueryRequest!.Properties
                .Select(static property => $"{property.WireName}:{property.IsRedacted}"))
            .IsEquivalentTo(["path:False", "ticket:True"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Bind_Should_Mask_Only_The_Named_Operation_Among_Those_Sharing_The_Wire_Name()
    {
        var plan = (await PinnedBindingAsync(MachineFileRead, PathWireName))();

        var properties = plan.Clients.SelectMany(static client => client.Operations)
            .SelectMany(static operation => (operation.QueryRequest?.Properties ?? [])
                .Select(property => (operation.OperationId, property.WireName, property.IsRedacted)))
            .ToArray();
        await Assert.That(properties.Where(static property => property.WireName == PathWireName)
                .Select(static property => $"{property.OperationId}:{property.WireName}:{property.IsRedacted}"))
            .IsEquivalentTo(
            [
                "experimental.machine.file.ticket:path:False", "experimental.artifacts.view:path:False", "experimental.skill.file:path:False",
                "experimental.machine.file.list:path:False", "experimental.machine.file.read:path:True", "experimental.fs.write:path:False",
                "fs.list:path:False", "fs.read:path:False",
            ], CollectionOrdering.Matching);
        await Assert.That(properties.Where(static property => property.IsRedacted)
                .Select(static property => $"{property.OperationId}:{property.WireName}"))
            .IsEquivalentTo(["experimental.machine.file.read:path"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("experimental.machine.file.gone", AbsentOperationProblem)]
    [Arguments("pty.connect", UnselectedOperationProblem)]
    public async Task Bind_Should_Refuse_A_Row_For_An_Operation_Outside_The_Selection(string operationId, string problem) =>
        await AssertRefusedAsync(operationId, Ticket, problem);

    [Test]
    [Arguments(MachineFileRead, "missing")]
    [Arguments("session.get", "sessionID")]
    [Arguments("pty.connect.token", "x-opencode-ticket")]
    [Arguments("experimental.skill.file", PathWireName)]
    public async Task Bind_Should_Refuse_A_Row_Naming_No_Query_Parameter(string operationId, string parameter) =>
        await AssertRefusedAsync(operationId, parameter, $"the operation has no query parameter '{parameter}'; remove this row");

    [Test]
    public async Task Bind_Should_Refuse_A_Row_On_A_Query_That_Rides_The_Request_Body() =>
        await AssertRefusedAsync("shell.create", "location", RidesBodyProblem);

    [Test]
    [Arguments("cursor")]
    [Arguments("search")]
    public async Task Bind_Should_Refuse_A_Row_On_A_Record_Derived_From_ListRequest(string parameter) =>
        await AssertRefusedAsync("session.list", parameter, ListRequestProblem);

    [Test]
    public async Task Bind_Should_Refuse_Only_The_Retired_String_Row_When_The_Ticket_Is_Retyped()
    {
        var exception = await BindRefusalsAsync(TicketQueryScenario(), TicketQueryCuration(keepTicketStringRow: true), WidgetList);

        await Assert.That(exception.Errors)
            .IsEquivalentTo([new BindingError(BindingErrorCategory.Curation, $"{WidgetList}:{Ticket}", RetiredStringProblem)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Bind_Should_Keep_The_Mask_On_A_Retyped_Ticket()
    {
        var document = await BindingTestHost.IngestAsync(TicketQueryScenario());

        var plan = new BindingTestHost().Bind(document, Selection(WidgetList), TicketQueryCuration(keepTicketStringRow: false));

        await Assert.That(plan.Clients.SelectMany(static client => client.Operations)
                .Single(static operation => operation.OperationId == WidgetList).QueryRequest!.Properties
                .Select(static property => $"{property.WireName}:{property.Kind}:{property.IsRedacted}"))
            .IsEquivalentTo(["path:Text:False", "ticket:BooleanText:True"], CollectionOrdering.Matching);
    }

    /// <summary>The pinned inputs with exactly one mask row, replacing whatever rows the pinned curation carries.</summary>
    private static async Task<Func<EmitPlan>> PinnedBindingAsync(string operationId, string parameter)
    {
        var (document, selection, curation) = await BindingTestHost.LoadPinnedInputsAsync();
        var masked = curation with { RedactedQueryParameters = [RedactedQueryParameter(operationId, parameter)] };
        return () => new BindingTestHost().Bind(document, selection, masked);
    }

    private static async Task AssertRefusedAsync(string operationId, string parameter, string problem)
    {
        var bind = await PinnedBindingAsync(operationId, parameter);

        var exception = Assert.Throws<BindingException>(() => bind());

        await Assert.That(exception.Errors)
            .IsEquivalentTo([new BindingError(BindingErrorCategory.Curation, $"{operationId}:{parameter}", problem)], CollectionOrdering.Matching);
    }
}
