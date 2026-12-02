using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Binding;

/// <summary>
/// The request-body claim renames a component key, not one reference, so it may take only a root
/// that the claiming bodies and the root itself alone reference. A body that is exactly a reference
/// to a root another reachable referrer shares makes no claim and binds as the component, so the
/// operation's request name never lands on an unrelated wire role.
/// </summary>
public sealed class RequestBodyRootNameResolverTests
{
    private const string Root = "Widget.CreateInput";
    private const string NestedSize = Root + "#/properties/size";
    private const string InfoDraft = "Widget.Info#/properties/draft";
    private const string InfoSize = "Widget.Info#/properties/size";
    private const string Create = "widget.create";
    private const string Get = "widget.get";
    private const string Update = "widget.update";
    private const string ComponentName = "WidgetCreateInput";
    private const string RequestName = "WidgetCreateRequest";

    [Test]
    [Arguments("property")]
    [Arguments("items")]
    [Arguments("branch")]
    [Arguments("response")]
    [Arguments("ordered")]
    public async Task Resolve_Should_Bind_A_Body_Root_Another_Reachable_Root_References_As_The_Component(string referrer)
    {
        string[] selected = referrer is "response" or "ordered" ? [Create, Get] : [Create];

        var plan = await BindAsync(BodyScenario(referrer), Curation(Groups("widget", RootGroup())), selected);

        await Assert.That(BodyTypeName(plan)).IsEqualTo(ComponentName);
        await Assert.That(plan.Models.Select(static model => model.Name)).Contains(ComponentName);
        await Assert.That(plan.Models.Select(static model => model.Name)).DoesNotContain(RequestName);
    }

    [Test]
    public async Task Resolve_Should_Bind_A_Root_Two_Selected_Bodies_Share_As_The_Component()
    {
        var plan = await BindAsync(BodyScenario("twin"), Curation(Groups("widget", RootGroup())), Create, Update);

        await Assert.That(plan.Clients.SelectMany(static client => client.Operations)
                .Where(static operation => operation.OperationId is Create or Update)
                .Select(static operation => operation.RequestBody!.TypeName))
            .IsEquivalentTo([ComponentName, ComponentName], CollectionOrdering.Matching);
        await Assert.That(plan.Models.Select(static model => model.Name)).DoesNotContain(RequestName);
    }

    [Test]
    public async Task Resolve_Should_Claim_A_Body_Only_Root()
    {
        var plan = await BindAsync(BodyScenario("none"), Curation(Groups("widget", RootGroup())));

        await Assert.That(BodyTypeName(plan)).IsEqualTo(RequestName);
        await Assert.That(plan.Models.Select(static model => model.Name)).DoesNotContain("WidgetCreateInput");
    }

    [Test]
    public async Task Resolve_Should_Refuse_A_Curated_Name_On_A_Claimed_Body_Root()
    {
        var exception = await BindRefusalsAsync(BodyScenario("none"),
            Curation(Groups("widget", RootGroup()), schemaNames: [SchemaName(Root, "WidgetDraft")]), Create);

        await Assert.That(exception.Errors).IsEquivalentTo([new BindingError(BindingErrorCategory.Naming, Root,
            $"request body resolved to 'WidgetDraft' instead of the operation-derived '{RequestName}'")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Resolve_Should_Claim_A_Recursive_Body_Root()
    {
        var plan = await BindAsync(BodyScenario("recursive"), Curation(Groups("widget", RootGroup())));

        await Assert.That(BodyTypeName(plan)).IsEqualTo(RequestName);
        await Assert.That(PropertyTypeName(plan, RequestName, "child")).IsEqualTo(RequestName);
    }

    [Test]
    public async Task Resolve_Should_Keep_A_Nested_Schema_Of_The_Root_Shared()
    {
        var plan = await BindAsync(BodyScenario("nested"), Curation(Groups("widget", RootGroup())));

        await AssertSizeStaysSharedAsync(plan);
    }

    [Test]
    public async Task Resolve_Should_Ignore_A_Referrer_No_Selected_Operation_Reaches()
    {
        var plan = await BindAsync(BodyScenario("unselected"), Curation(Groups("widget", RootGroup())));

        await Assert.That(BodyTypeName(plan)).IsEqualTo(RequestName);
        await Assert.That(plan.Models.Select(static model => model.Name)).DoesNotContain("WidgetArchive");
    }

    [Test]
    public async Task Resolve_Should_Refuse_An_Inline_Body_Root_Two_Selected_Bodies_Share_Through_An_Alias()
    {
        var exception = await BindRefusalsAsync(BodyScenario("inline-twin"),
            Curation(Groups("widget", RootGroup()), schemaAliases: [Alias(InlineBody(Update), InlineBody(Create))]), Create, Update);

        await Assert.That(exception.Errors).IsEquivalentTo([new BindingError(BindingErrorCategory.Naming, InlineBody(Create),
            $"request body root is claimed as both '{RequestName}' and 'WidgetUpdateRequest' by selected operations")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Bind_Should_Refuse_A_Location_Selector_On_A_Body_That_Binds_As_A_Shared_Component()
    {
        var exception = await BindRefusalsAsync(BodyScenario("response-location"), Curation(Groups("widget", RootGroup())), Create, Get);

        await Assert.That(exception.Errors.Select(static error => error.Problem))
            .Contains($"the location selector cannot ride the request body, which binds as the shared component '{ComponentName}'");
    }

    [Test]
    public async Task Resolve_Should_Bind_A_Body_Root_An_Alias_Rewrites_Onto_As_The_Component()
    {
        var plan = await BindAsync(BodyScenario("alias"),
            Curation(Groups("widget", RootGroup()), schemaAliases: [Alias(InfoDraft, Root)]), Create);

        await Assert.That(BodyTypeName(plan)).IsEqualTo(ComponentName);
        await Assert.That(PropertyTypeName(plan, "WidgetInfo", "draft")).IsEqualTo(ComponentName);
    }

    [Test]
    public async Task Resolve_Should_Bind_A_Body_Root_Whose_Promoted_Child_An_Alias_Shares_As_The_Component()
    {
        var plan = await BindAsync(BodyScenario("promoted-child"),
            Curation(Groups("widget", RootGroup()), schemaAliases: [Alias(InfoSize, NestedSize)]), Create);

        await Assert.That(BodyTypeName(plan)).IsEqualTo(ComponentName);
        await Assert.That(plan.Models.Select(static model => model.Name)).DoesNotContain(RequestName);
    }

    /// <summary>
    /// The pinned shape: an alias folds another request's size onto the root's nested size, which
    /// references the nested key and leaves the root itself referenced by its body alone.
    /// </summary>
    [Test]
    public async Task Resolve_Should_Claim_A_Root_Whose_Nested_Key_An_Alias_Targets()
    {
        var curation = Curation(Groups("widget", RootGroup()), schemaAliases: [Alias(InfoSize, NestedSize)],
            schemaNames: [SchemaName(NestedSize, "WidgetSize")]);

        var plan = await BindAsync(BodyScenario("nested-alias"), curation);

        await AssertSizeStaysSharedAsync(plan);
    }

    private static async Task AssertSizeStaysSharedAsync(EmitPlan plan)
    {
        await Assert.That(BodyTypeName(plan)).IsEqualTo(RequestName);
        await Assert.That(PropertyTypeName(plan, RequestName, "size")).IsEqualTo("WidgetSize");
        await Assert.That(PropertyTypeName(plan, "WidgetInfo", "size")).IsEqualTo("WidgetSize");
    }

    private static async Task<EmitPlan> BindAsync(SpecScenario scenario, GenerationCuration curation, params string[] selected)
    {
        var document = await BindingTestHost.IngestAsync(scenario);

        return new BindingTestHost().Bind(document, Selection(selected.Length == 0 ? [Create] : selected), curation);
    }

    private static string InlineBody(string operationId) => $"op:{operationId}#/requestBody/content/application~1json/schema";

    private static string BodyTypeName(EmitPlan plan) =>
        plan.Clients.SelectMany(static client => client.Operations).Single(static operation => operation.OperationId == Create).RequestBody!.TypeName;

    private static string PropertyTypeName(EmitPlan plan, string model, string wireName) =>
        ((NamedTypeReferencePlan)plan.Models.OfType<ObjectModelPlan>().Single(candidate => candidate.Name == model)
            .Properties.Single(property => property.WireName == wireName).Type).Name;

    /// <summary>
    /// The body root and one referrer shape per case; <c>widget.get</c> is selected only where a
    /// case says so, so its schemas are reachable only then.
    /// </summary>
    private static SpecScenario BodyScenario(string referrer) => SpecScenario.Define(spec =>
    {
        _ = spec
            .WithSchema(Root, schema => _ = referrer switch
            {
                "nested" => Titled(schema).Property("size", static property => property.Ref("Widget.Size"), required: true),
                "nested-alias" => Titled(schema).Property("size", Size, required: true),
                "promoted-child" => Titled(schema).Property("size", RecursiveSize, required: true),
                "recursive" => Titled(schema).Property("child", static property => property.Ref(Root), required: true),
                _ => Titled(schema),
            })
            .WithSchema("Widget.Size", Size)
            .WithSchema("Widget.Card", static schema => schema
                .Type("object")
                .Property("label", static property => property.Type("string"), required: true))
            .WithSchema("Widget.Draft", static schema => schema.AnyOf(static branch => branch.Ref(Root), static branch => branch.Ref("Widget.Card")))
            .WithSchema("Widget.Archive", static schema => schema
                .Type("object")
                .Property("draft", static property => property.Ref(Root), required: true))
            .WithSchema("Widget.Info", schema => Referrer(
                schema.Type("object").Property("id", static property => property.Type("string"), required: true), referrer))
            .WithOperation(Create, method: "post", path: "/api/widget", configure: operation => CreateBody(operation, referrer)
                .Response(200, "application/json", static schema => schema.Ref("Widget.Info")))
            .WithOperation(Get, path: "/api/widget/archive", configure: operation => operation
                .Response(200, "application/json", schema => schema.Ref(referrer is "response" or "ordered" or "response-location" ? Root : "Widget.Archive")));
        if (referrer is "twin" or "inline-twin")
        {
            _ = spec.WithOperation(Update, method: "put", path: "/api/widget/update", configure: operation => operation
                .RequestBody("application/json", body => _ = referrer == "twin" ? body.Ref(Root) : Titled(body), required: true)
                .Response(200, "application/json", static schema => schema.Ref("Widget.Info")));
        }
    });

    private static OperationBuilder CreateBody(OperationBuilder operation, string referrer) => referrer switch
    {
        "inline-twin" => operation.RequestBody("application/json", static body => Titled(body), required: true),
        "response-location" => operation.RequestBody("application/json", static body => body.Ref(Root), required: true)
            .Parameter("location", "query", static schema => schema.Type("object").AdditionalPropertiesFalse()
                .Property("directory", static property => property.AnyOf(static branch => branch.Type("string"), static branch => branch.Type("null"))),
                deepObject: true),
        _ => operation.RequestBody("application/json", static body => body.Ref(Root), required: true),
    };

    private static void Referrer(SchemaBuilder info, string referrer) => _ = referrer switch
    {
        "property" or "ordered" => info.Property("draft", static property => property.Ref(Root), required: true),
        "items" => info.Property("drafts", static property => property.Type("array").Items(static item => item.Ref(Root)), required: true),
        "branch" => info.Property("draft", static property => property.Ref("Widget.Draft"), required: true),
        "alias" => info.Property("draft", static property => Titled(property), required: true),
        "nested" => info.Property("size", static property => property.Ref("Widget.Size"), required: true),
        "nested-alias" => info.Property("size", Size, required: true),
        "promoted-child" => info.Property("size", RecursiveSize, required: true),
        _ => info,
    };

    private static SchemaBuilder Titled(SchemaBuilder schema) => schema
        .Type("object")
        .Property("title", static property => property.Type("string"), required: true);

    private static void Size(SchemaBuilder schema) => schema
        .Type("object")
        .Property("width", static property => property.Type("integer"), required: true);

    private static void RecursiveSize(SchemaBuilder schema) =>
        Titled(schema).Property("child", static property => property.Ref(Root), required: true);

}
