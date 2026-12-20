using OpenCode.Sdk.Tools.Generator.Ingestion.Models;
using OpenCode.Sdk.Tools.Tests.Generator.Ingestion.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tools.Tests.Generator.Ingestion.Projection;

public sealed class OperationProjectorTests
{
    [Test]
    public async Task Project_Should_Preserve_Order_And_Derive_Segments()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec
            .WithOperation("session.list", path: "/api/session")
            .WithOperation("agent.list", path: "/api/agent"));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations).Count().IsEqualTo(2);
        await Assert.That(result.Operations[0].OperationId).IsEqualTo("session.list");
        await Assert.That(result.Operations[0].Segments[0]).IsEqualTo("session");
        await Assert.That(result.Operations[0].Segments[1]).IsEqualTo("list");
        await Assert.That(result.Operations[1].OperationId).IsEqualTo("agent.list");
        await Assert.That(result.Operations[1].Segments[0]).IsEqualTo("agent");
        await Assert.That(result.Operations[1].Segments[1]).IsEqualTo("list");
    }

    [Test]
    public async Task Project_Should_Refuse_An_Unrepaired_Group_Qualified_Identity()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("server.experimental.persistentPty.list", path: "/api/experimental/pty"));

        var ex = await host.ProjectExpectingRefusalAsync(scenario);

        await Assert.That(ex.Message).Contains("group/action convention");
        await Assert.That(ex.Message).Contains("server.experimental.persistentPty.list");
    }

    [Test]
    public async Task Project_Should_Preserve_Deep_Operation_Segments()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.revert.stage"));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Segments).Count().IsEqualTo(3);
        await Assert.That(result.Operations[0].Segments[0]).IsEqualTo("session");
        await Assert.That(result.Operations[0].Segments[1]).IsEqualTo("revert");
        await Assert.That(result.Operations[0].Segments[2]).IsEqualTo("stage");
    }

    [Test]
    public async Task Project_Should_Record_Trailing_Wildcard_Path()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("fs.read", path: "/api/fs/read/*"));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].HasWildcardPath).IsTrue();
        await Assert.That(result.Operations[0].Path).IsEqualTo("/api/fs/read/*");
    }

    [Test]
    public async Task Project_Should_Refuse_Non_Trailing_Wildcard_Path()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("fs.read", path: "/api/*/read"));

        var ex = await host.ProjectExpectingRefusalAsync(scenario);

        await Assert.That(ex.Message).Contains("wildcard");
        await Assert.That(ex.Message).Contains("/api/*/read");
    }

    [Test]
    public async Task Project_Should_Record_WebSocket_Flag()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("pty.connect", configure: operation =>
            operation.Extension("x-websocket", "true")));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].IsWebSocket).IsTrue();
    }

    [Test]
    public async Task Project_Should_Record_Deprecation_And_Documentation()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.old", configure: operation => operation
            .Deprecated()
            .Summary("Old operation")
            .Description("Use the replacement.")));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].IsDeprecated).IsTrue();
        await Assert.That(result.Operations[0].Summary).IsEqualTo("Old operation");
        await Assert.That(result.Operations[0].Description).IsEqualTo("Use the replacement.");
    }

    [Test]
    public async Task Project_Should_Ignore_Known_Operation_Metadata()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.list", configure: operation => operation
            .WithIgnoredTagsAndSecurity()
            .Extension("x-codeSamples", "[]")));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Project_Should_Refuse_Duplicate_OperationId()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec
            .WithOperation("session.get", path: "/api/session/one")
            .WithOperation("session.get", path: "/api/session/two"));

        var ex = await host.ProjectExpectingRefusalAsync(scenario);

        await Assert.That(ex.Message).Contains("duplicate operationId");
        await Assert.That(ex.Message).Contains("session.get");
    }

    [Test]
    [Arguments("get")]
    [Arguments("post")]
    [Arguments("put")]
    [Arguments("patch")]
    [Arguments("delete")]
    public async Task Project_Should_Admit_Supported_Methods(string method)
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("test.method", method));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Method).IsEqualTo(method);
    }

    [Test]
    public async Task Project_Should_Project_DeepObject_Parameter()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("search.list", configure: operation => operation
            .Parameter("filter", "query", schema => schema.Type("object").EmptyProperties(), deepObject: true)));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Parameters[0].IsDeepObject).IsTrue();
        await Assert.That(result.Operations[0].Parameters[0].Location).IsEqualTo(SpecParameterLocation.Query);
    }

    [Test]
    public async Task Project_Should_Project_Header_Parameter()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("pty.token", configure: operation => operation
            .Parameter("x-opencode-ticket", "header", schema => schema.Type("string"), required: true)));

        var result = await host.ProjectAsync(scenario);

        var parameter = result.Operations[0].Parameters[0];
        await Assert.That(parameter.Location).IsEqualTo(SpecParameterLocation.Header);
        await Assert.That(parameter.Name).IsEqualTo("x-opencode-ticket");
        await Assert.That(parameter.IsRequired).IsTrue();
    }

    [Test]
    public async Task Project_Should_Preserve_Parameter_Order_And_Bracketed_Name()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("search.list", configure: operation => operation
            .Parameter("query", "query", schema => schema.Type("string"))
            .Parameter("filter[status]", "query", schema => schema.Type("string"))));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Parameters).Count().IsEqualTo(2);
        await Assert.That(result.Operations[0].Parameters[0].Name).IsEqualTo("query");
        await Assert.That(result.Operations[0].Parameters[1].Name).IsEqualTo("filter[status]");
    }

    [Test]
    public async Task Project_Should_Project_Boolean_Enum_Parameter_As_Union()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("search.list", configure: operation => operation
            .Parameter("enabled", "query", schema => schema.AnyOf(
                branch => branch.Type("boolean"),
                branch => branch.Type("boolean").BooleanEnum(true)))));

        var result = await host.ProjectAsync(scenario);

        var reference = (RefNode)result.Operations[0].Parameters[0].Schema;
        await Assert.That(result.Schemas[reference.Target]).IsTypeOf<UnionNode>();
    }

    [Test]
    public async Task Project_Should_Project_Required_Request_Body()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.create", method: "post", configure: operation => operation
            .RequestBody("application/json", schema => schema.Type("string"), required: true)));

        var result = await host.ProjectAsync(scenario);

        var requestBody = result.Operations[0].RequestBody;
        await Assert.That(requestBody).IsNotNull();
        await Assert.That(requestBody!.ContentType.Stripped).IsEqualTo("application/json");
        await Assert.That(requestBody.IsRequired).IsTrue();
        await Assert.That(requestBody.Schema).IsTypeOf<PrimitiveNode>();
    }

    [Test]
    public async Task Project_Should_Refuse_Undeclared_Path_Token()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.get", path: "/api/session/{sessionID}"));

        var ex = await host.ProjectExpectingRefusalAsync(scenario);

        await Assert.That(ex.Message).Contains("sessionID");
        await Assert.That(ex.Message).Contains("not declared");
    }

    [Test]
    public async Task Project_Should_Refuse_Path_Parameter_Absent_From_Template()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.get", path: "/api/session", configure: operation => operation
            .Parameter("sessionID", "path", schema => schema.Type("string"), required: true)));

        var ex = await host.ProjectExpectingRefusalAsync(scenario);

        await Assert.That(ex.Message).Contains("sessionID");
        await Assert.That(ex.Message).Contains("path");
    }

    [Test]
    public async Task Project_Should_Sort_Responses_By_Status_Code()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec.WithOperation("session.get", configure: operation => operation
            .Response(404)
            .Response(200)));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Responses).Count().IsEqualTo(2);
        await Assert.That(result.Operations[0].Responses[0].StatusCode).IsEqualTo(200);
        await Assert.That(result.Operations[0].Responses[1].StatusCode).IsEqualTo(404);
    }

    [Test]
    public async Task Project_Should_Promote_The_Plugin_Gui_Include_Query_Enum()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(static spec => spec
            .WithRawTopLevelFromFixture("paths", "plugin-gui-query.json")
            .WithSchema("Plugin.ID", static schema => schema.Type("string")));

        var result = await host.ProjectAsync(scenario);

        var parameters = result.Operations[0].Parameters;
        await Assert.That(parameters[2].Schema).IsEqualTo(new RefNode { Target = "op:plugin.gui#/parameters/2/schema" });
        await Assert.That(result.Schemas["op:plugin.gui#/parameters/2/schema"]).IsTypeOf<EnumNode>();
        var promoted = (EnumNode)result.Schemas["op:plugin.gui#/parameters/2/schema"];
        await Assert.That(promoted.Values).IsEquivalentTo(["files"], CollectionOrdering.Matching);
        await Assert.That(promoted.Format).IsNull();
        await Assert.That(parameters[3].Schema).IsEqualTo(new PrimitiveNode { Kind = PrimitiveKind.String });
    }

    /// <summary>
    /// Each row changes one fact of the plain query string enum of one value, so the parameter keeps the
    /// literal (or the wrapper, or the reference) the schema projector made of it, and the operation owns
    /// no promoted schema.
    /// </summary>
    [Test]
    [Arguments("header")]
    [Arguments("const")]
    [Arguments("formatted")]
    [Arguments("boolean")]
    [Arguments("number")]
    [Arguments("nullable")]
    [Arguments("wrapped")]
    [Arguments("referenced")]
    public async Task Project_Should_Keep_A_One_Value_Enum_A_Literal_Outside_A_Plain_Query_String_Enum(string shape)
    {
        var location = shape == "header" ? "header" : "query";
        var schema = shape == "header" ? OneValueQueryShapes.Plain : OneValueQueryShapes.Outside(shape);
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(spec => spec
            .WithSchema(OneValueQueryShapes.Component, OneValueQueryShapes.Plain)
            .WithOperation("search.list", configure: operation => operation.Parameter("include", location, schema)));

        var result = await host.ProjectAsync(scenario);

        await Assert.That(result.Operations[0].Parameters[0].Schema).IsEqualTo(OutsideProjection(shape));
        await Assert.That(result.Schemas[OneValueQueryShapes.Component]).IsEqualTo(OneValueLiteral());
        await Assert.That(result.Schemas.Keys.Where(static key => key.StartsWith("op:search.list#", StringComparison.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task Project_Should_Keep_A_One_Value_String_Enum_Request_Body_Property_A_Literal()
    {
        var host = new OperationProjectionTestHost();
        var scenario = SpecScenario.Define(static spec => spec.WithOperation("search.create", method: "post", configure: static operation => operation
            .RequestBody("application/json", static schema => schema.Type("object").Property("include", OneValueQueryShapes.Plain, required: true), required: true)));

        var result = await host.ProjectAsync(scenario);

        var body = (RefNode)result.Operations[0].RequestBody!.Schema;
        var properties = ((ObjectNode)result.Schemas[body.Target]).Properties;
        await Assert.That(properties.Select(static property => property.Name)).IsEquivalentTo(["include"], CollectionOrdering.Matching);
        await Assert.That(properties[0].Schema).IsEqualTo(OneValueLiteral());
    }

    private static SchemaNode OutsideProjection(string shape) => shape switch
    {
        "header" or "wrapped" => OneValueLiteral(),
        "const" => OneValueLiteral() with { Dialect = LiteralDialect.Const },
        "formatted" => OneValueLiteral() with { Format = "token" },
        "boolean" => new LiteralNode { Kind = LiteralKind.Boolean, Value = "true", Dialect = LiteralDialect.SingleValueEnum },
        "number" => new LiteralNode { Kind = LiteralKind.Number, Value = "3", Dialect = LiteralDialect.SingleValueEnum },
        "nullable" => new NullableNode { Inner = OneValueLiteral() },
        "referenced" => new RefNode { Target = OneValueQueryShapes.Component },
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Unknown one-value row."),
    };

    private static LiteralNode OneValueLiteral() =>
        new() { Kind = LiteralKind.String, Value = "files", Dialect = LiteralDialect.SingleValueEnum };
}
