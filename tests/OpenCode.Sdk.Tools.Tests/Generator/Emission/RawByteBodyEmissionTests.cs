using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;
using OpenCode.Sdk.Tools.Tests.Support;
using TUnit.Assertions.Enums;
using static OpenCode.Sdk.Tools.Tests.Support.BindingScenarioData;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission;

public sealed class RawByteBodyEmissionTests
{
    /// <summary>
    /// A raw-byte body binds as the caller's stream after a standalone query record that has a required member: the record
    /// is a required first argument, and the generated client compiles.
    /// </summary>
    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Put_The_Caller_Stream_After_A_Required_Query_Record()
    {
        var plan = await BindFileWriteAsync(queryRequired: true);

        var sources = SourceEmitter.Emit(plan);

        var clientSource = EmitterSnapshot.Create([sources.Single(static source => source.RelativePath == "OpenCodeClient.cs")]);
        await Assert
            .That(clientSource)
            .Contains(
                "public virtual Task<FileWriteResponse> WriteFileAsync(FileWriteRequest request, Stream content, OpenCodeRequestOptions? requestOptions = null, CancellationToken cancellationToken = default)");
        await Assert.That(await GeneratedSourceCompiler.CompileWithSdkCoreAsync(sources)).IsEmpty();
    }

    /// <summary>
    /// A raw-byte body binds as the caller's stream before an optional standalone query record in the declaration and
    /// its parameter documentation. The generated client compiles.
    /// </summary>
    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Compile_A_Caller_Stream_When_Its_Query_Record_Is_Optional()
    {
        var plan = await BindFileWriteAsync(queryRequired: false);

        var sources = SourceEmitter.Emit(plan);

        var clientSource = EmitterSnapshot.Create([sources.Single(static source => source.RelativePath == "OpenCodeClient.cs")]);
        await Assert
            .That(clientSource)
            .Contains(
                "public virtual Task<FileWriteResponse> WriteFileAsync(Stream content, FileWriteRequest? request = null, OpenCodeRequestOptions? requestOptions = null, CancellationToken cancellationToken = default)");
        var method = (await CSharpSyntaxTree.ParseText(clientSource).GetRootAsync())
            .DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(static declaration => declaration.Identifier.ValueText == "WriteFileAsync");
        var documentedParameters = method.GetLeadingTrivia().Select(static trivia => trivia.GetStructure())
            .OfType<DocumentationCommentTriviaSyntax>()
            .SelectMany(static comment => comment.DescendantNodes().OfType<XmlNameAttributeSyntax>())
            .Where(static attribute => attribute.Parent is XmlElementStartTagSyntax { Name.LocalName.ValueText: "param" }
                or XmlEmptyElementSyntax { Name.LocalName.ValueText: "param" })
            .Select(static attribute => attribute.Identifier.Identifier.ValueText);
        var declaredParameters = method.ParameterList.Parameters.Select(static parameter => parameter.Identifier.ValueText);
        await Assert.That(documentedParameters).IsEquivalentTo(declaredParameters, CollectionOrdering.Matching);

        await Assert.That(await GeneratedSourceCompiler.CompileWithSdkCoreAsync(sources)).IsEmpty();
    }

    private static async Task<EmitPlan> BindFileWriteAsync(bool queryRequired)
    {
        var document = await BindingTestHost.IngestAsync(SpecScenario.Define(spec => spec
            .WithSchema("FileWritten", static schema => schema
                .Type("object")
                .Property("path", static property => property.Type("string"), required: true))
            .WithTaggedError("FileBadRequestError", "FileBadRequestError")
            .WithOperation("file.write", method: "post", path: "/api/file/write", configure: operation => operation
                .Parameter("path", "query", static schema => schema.Type("string"), required: queryRequired)
                .RequestBody("application/octet-stream", static schema => schema.Type("string").Format("binary"), required: true)
                .Response(200, "application/json", static schema => schema.Ref("FileWritten"))
                .Response(400, "application/json", static schema => schema.Ref("FileBadRequestError")))));
        var plan = new BindingTestHost().Bind(document, Selection("file.write"), Curation(
            Groups("file", RootGroup()),
            operationNames: [OperationName("file.write", "WriteFileAsync")],
            stringQueryParameters: [StringQueryParameter("file.write", "path")]));
        var operation = plan.Clients.SelectMany(static client => client.Operations).Single();

        await Assert.That(operation.QueryRequest).IsNotNull();
        await Assert.That(operation.QueryRequest!.HasRequiredMember).IsEqualTo(queryRequired);
        await Assert.That(operation.QueryRequest.RidesRequestBody).IsFalse();
        await Assert.That(operation.RequestBody).IsNotNull();
        await Assert.That(operation.RequestBody!.IsBinary).IsTrue();
        await Assert.That(operation.RequestBody.IsOptional).IsFalse();
        return plan;
    }
}
