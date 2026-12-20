using OpenCode.Sdk.Tools.Generator.Binding;
using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Generator.Ingestion.Models;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Binding;

public sealed class QueryRequestFacetBinderTests
{
    [Test]
    [Arguments("single", null, "Host.")]
    [Arguments("nullable", null, "Host.")]
    [Arguments("plain", null, "Target.")]
    [Arguments("enum", null, "Host.")]
    [Arguments("single", "Own.", "Own.")]
    [Arguments("nullable", "Own.", "Own.")]
    [Arguments("plain", "Own.", "Own.")]
    [Arguments("enum", "Own.", "Own.")]
    public async Task Bind_Should_Prefer_The_Parameter_Then_Its_Schema_Over_Its_Target(string shape, string? own, string expected)
    {
        void ParameterSchema(SchemaBuilder schema)
        {
            _ = shape switch
            {
                "nullable" => schema.AnyOf(static branch => branch.Ref("Target"), static branch => branch.Type("null")),
                "plain" => schema.Ref("Target"),
                _ => schema.AnyOf(branch => branch.Ref(shape == "enum" ? "EnumTarget" : "Target")),
            };
            if (shape != "plain")
            {
                schema.Description("Host.");
            }
        }
        var context = await CreateContextAsync(operation => operation.Parameter("state", "query", ParameterSchema, description: own),
            static spec => spec
                .WithSchema("Target", static schema => schema.Type("string").Enum("true", "false").Description("Target."))
                .WithSchema("EnumTarget", static schema => schema.Type("string").Enum("open", "closed").Description("Target.")),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["EnumTarget"] = "EnumTarget" });
        var result = new QueryRequestFacetBinder(context).Bind();
        await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Bound>();
        var property = ((FacetResult<QueryRequestPlan?>.Bound)result).Value!.Properties.Single();
        await Assert.That(property.Description).IsEqualTo(expected);
    }

    [Test]
    public async Task Bind_Should_Prefer_The_Location_Parameter_Own_Description()
    {
        var context = await CreateContextAsync(static operation => operation.Parameter("location", "query", static schema => schema
                .Type("object").AdditionalPropertiesFalse().Description("Schema.")
                .Property("directory", static property => property.AnyOf(static branch => branch.Type("string"), static branch => branch.Type("null"))),
            deepObject: true, description: "Own."));
        var result = new QueryRequestFacetBinder(context).Bind();
        await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Bound>();
        var property = ((FacetResult<QueryRequestPlan?>.Bound)result).Value!.Properties.Single();
        await Assert.That(property.Description).IsEqualTo("Own.");
    }

    [Test]
    [Arguments(false, false, "directory")]
    [Arguments(true, false, "directory")]
    [Arguments(false, true, "directory")]
    [Arguments(true, true, "directory")]
    [Arguments(false, false, "other")]
    [Arguments(true, false, "other")]
    [Arguments(false, false, "directory", true)]
    public async Task Bind_Should_Admit_Only_Optional_Location_Selectors(bool wrapped, bool required, string member, bool formatted = false)
    {
        void Selector(SchemaBuilder schema) => schema.Type("object").AdditionalPropertiesFalse()
            .Property(member, static property => property.AnyOf(
                static branch => branch.Type("string"), static branch => branch.Type("null")));
        var context = await CreateContextAsync(operation => operation.Parameter("location", "query", schema =>
        {
            if (wrapped)
            {
                schema.AnyOf(Selector, static branch => branch.Type("null"));
            }
            else
            {
                Selector(schema);
            }
            if (formatted)
            {
                schema.Format("uri");
            }
        }, required: required, deepObject: true));
        var result = new QueryRequestFacetBinder(context).Bind();
        if (required || member != "directory" || formatted)
        {
            await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Refused>();
            await Assert.That(((FacetResult<QueryRequestPlan?>.Refused)result).Errors).IsEquivalentTo([
                new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'location' uses deep-object encoding outside the optional location selector shape"),
            ], CollectionOrdering.Matching);
            return;
        }
        await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Bound>();
        var property = ((FacetResult<QueryRequestPlan?>.Bound)result).Value!.Properties.Single();
        await Assert.That(property.PropertyName).IsEqualTo("Location");
        await Assert.That(property.Kind).IsEqualTo(QueryValueKind.Location);
        await Assert.That(property.IsRequired).IsFalse();
        await Assert.That(QueryRequestEmitter.EmitProperty(property).Type.ToString()).IsEqualTo("LocationSelector?");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Bind_Should_Refuse_The_Whole_Facet_When_One_Parameter_Is_Unclassified(bool multiple)
    {
        var context = await CreateContextAsync(operation =>
        {
            operation.Parameter("good", "query", static schema => schema.Type("string").Enum("true", "false"))
                .Parameter("search", "query", static schema => schema.Type("string"));
            if (multiple)
            {
                operation.Parameter("bad", "query", static schema => schema.Type("array").Items(static item => item.Type("string")));
            }
        });
        var result = new QueryRequestFacetBinder(context).Bind();
        await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Refused>();
        var expected = new List<BindingError>
        {
            new(BindingErrorCategory.Curation, "widget.list:search",
                "the query parameter is a plain string that no curation row classifies: add a queryParameterTypes row when upstream decodes it as a number, or a stringQueryParameters row that says why it stays a string") { Kind = BindingErrorKind.MissingRow },
        };
        if (multiple)
        {
            expected.Add(new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'bad' has an unsupported schema shape"));
        }
        await Assert.That(((FacetResult<QueryRequestPlan?>.Refused)result).Errors).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(context.Errors.Snapshot()).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Bind_Should_Refuse_An_Enum_Without_A_Generated_Model(bool referencedNullable)
    {
        var context = referencedNullable
            ? await CreateContextAsync(static operation => operation.Parameter("state", "query", static schema => schema.Ref("State")),
                static spec => spec.WithSchema("State", static schema => schema.AnyOf(
                    static branch => branch.Type("string").Enum("open", "closed"), static branch => branch.Type("null"))))
            : await CreateContextAsync(static operation => operation.Parameter("state", "query",
                static schema => schema.Type("string").Enum("open", "closed")));
        var result = new QueryRequestFacetBinder(context).Bind();
        await Assert.That(result).IsTypeOf<FacetResult<QueryRequestPlan?>.Refused>();
        await Assert.That(((FacetResult<QueryRequestPlan?>.Refused)result).Errors).IsEquivalentTo([
            new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'state' binds an enum that has no generated model"),
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Bind_Should_Keep_A_Referenced_Nullable_Enum_Refused(bool fullPipeline)
    {
        var document = await BindingTestHost.IngestAsync(SpecScenario.Define(static spec => spec
            .WithSchema("State", static schema => schema.AnyOf(
                static branch => branch.Type("string").Enum("open", "closed"), static branch => branch.Type("null")))
            .WithOperation("widget.list", configure: static operation => operation
                .WithoutResponse(200).Response(204)
                .Parameter("state", "query", static schema => schema.Ref("State")))));
        if (!fullPipeline)
        {
            await Assert.That(QueryEnumShapePolicy.ResolveModelKey(new RefNode { Target = "State" }, document.Schemas)).IsNull();
            return;
        }

        var exception = Assert.Throws<BindingException>(() => new BindingTestHost().Bind(document,
            Selection("widget.list"), Curation(Groups("widget", RootGroup()))));
        await Assert.That(exception.Errors).IsEquivalentTo([
            new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'state' binds an enum that has no generated model"),
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Bind_Should_Bind_A_One_Value_Inline_Query_Enum_To_A_Generated_Enum(bool required)
    {
        var document = await IngestIncludeAsync(static schema => schema.Type("string").Enum("full-text"), required);

        var plan = new BindingTestHost().Bind(document, Selection("widget.list"), Curation(Groups("widget", RootGroup())));

        var property = plan.Clients.SelectMany(static client => client.Operations).Single().QueryRequest!.Properties.Single();
        await Assert.That(property.WireName).IsEqualTo("include");
        await Assert.That(property.PropertyName).IsEqualTo("Include");
        await Assert.That(property.Kind).IsEqualTo(QueryValueKind.Enum);
        await Assert.That(property.EnumTypeName).IsEqualTo("WidgetListRequestInclude");
        await Assert.That(property.IsRequired).IsEqualTo(required);
        var model = plan.Models.OfType<EnumModelPlan>().Single();
        await Assert.That(model.Name).IsEqualTo("WidgetListRequestInclude");
        await Assert.That(model.Values.Select(static value => (value.Name, value.WireValue)))
            .IsEquivalentTo([("FullText", "full-text")], CollectionOrdering.Matching);
    }

    /// <summary>
    /// Each row changes one fact of the plain query string enum of one value, so the parameter stays a
    /// literal the query facet has no shape for, and the refusal stands.
    /// </summary>
    [Test]
    [Arguments("const")]
    [Arguments("formatted")]
    [Arguments("boolean")]
    [Arguments("number")]
    [Arguments("nullable")]
    [Arguments("wrapped")]
    [Arguments("referenced")]
    public async Task Bind_Should_Refuse_A_One_Value_Query_Parameter_Outside_The_Plain_String_Enum(string shape)
    {
        var document = await IngestIncludeAsync(OneValueQueryShapes.Outside(shape),
            schemas: shape == "referenced" ? static spec => spec.WithSchema(OneValueQueryShapes.Component, OneValueQueryShapes.Plain) : null);

        var exception = Assert.Throws<BindingException>(() => new BindingTestHost().Bind(document,
            Selection("widget.list"), Curation(Groups("widget", RootGroup()))));
        await Assert.That(exception.Errors).IsEquivalentTo([
            new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'include' has an unsupported schema shape"),
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Bind_Should_Distinguish_An_Absent_Query_From_A_Refused_Query()
    {
        var absent = new QueryRequestFacetBinder(await CreateContextAsync(static _ => { })).Bind();
        await Assert.That(absent).IsTypeOf<FacetResult<QueryRequestPlan?>.Bound>();
        await Assert.That(((FacetResult<QueryRequestPlan?>.Bound)absent).Value).IsNull();
        var refused = new QueryRequestFacetBinder(await CreateContextAsync(static operation => operation
            .Parameter("bad", "query", static schema => schema.Type("integer")))).Bind();
        await Assert.That(refused).IsTypeOf<FacetResult<QueryRequestPlan?>.Refused>();
        await Assert.That(((FacetResult<QueryRequestPlan?>.Refused)refused).Errors).IsEquivalentTo([
            new BindingError(BindingErrorCategory.Operation, "widget.list", "query parameter 'bad' has an unsupported schema shape"),
        ], CollectionOrdering.Matching);
    }

    private static Task<SpecDocument> IngestIncludeAsync(Action<SchemaBuilder> include, bool required = false,
        Action<SpecDocumentBuilder>? schemas = null) =>
        BindingTestHost.IngestAsync(SpecScenario.Define(spec =>
        {
            schemas?.Invoke(spec);
            spec.WithOperation("widget.list", configure: operation => operation
                .WithoutResponse(200).Response(204)
                .Parameter("include", "query", include, required: required));
        }));

    private static async Task<OperationFacetContext> CreateContextAsync(Action<OperationBuilder> configure,
        Action<SpecDocumentBuilder>? configureSchemas = null, IReadOnlyDictionary<string, string>? typeNames = null)
    {
        var document = await BindingTestHost.IngestAsync(SpecScenario.Define(spec =>
        {
            configureSchemas?.Invoke(spec);
            spec.WithOperation("widget.list", configure: configure);
        }));
        var errors = new BindingErrorCollector();
        var names = typeNames ?? new Dictionary<string, string>(StringComparer.Ordinal);
        return new OperationFacetContext(document, document.Operations.Single(), Curation(Groups("widget", RootGroup())), names, errors,
            new TypePlanBinder(document.Schemas, names, errors));
    }
}
