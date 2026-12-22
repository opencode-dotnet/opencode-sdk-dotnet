using System.Text;
using OpenCode.Sdk.Tools.Generator.Binding.Models;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission;

public sealed class ClientEmitterTests
{
    [Test]
    public async Task Emit_Should_Produce_Virtual_Delegating_Clients()
    {
        var sources = ClientEmitter.Emit(EmitterPlanFixture.CreateClientPlans(), EmitterPlanFixture.Create().Namespaces);

        await Verify(EmitterSnapshot.Create(sources));
    }

    [Test]
    public async Task Emit_Should_Produce_Internal_Raw_Clients()
    {
        var sources = ClientEmitter.Emit(EmitterPlanFixture.CreateInternalRawClientPlans(), EmitterPlanFixture.Create().Namespaces);

        await Verify(EmitterSnapshot.Create(sources));
    }

    [Test]
    public async Task Emit_Should_Pass_A_Declared_Header_Into_The_Pipeline()
    {
        var source = EmitInternalRawSource("Ptys/Internal/PtyRawClient.cs");

        await Assert.That(source).Contains("string? xOpencodeTicket = null");
        await Assert.That(source).Contains("var declaredHeaders = new List<DeclaredHeader>(1);");
        await Assert.That(source).Contains("declaredHeaders.Add(new DeclaredHeader(\"x-opencode-ticket\", xOpencodeTicket));");
        await Assert.That(source).Contains("declaredHeaders: declaredHeaders");
    }

    private static string EmitInternalRawSource(string relativePath) =>
        EmitSource(EmitterPlanFixture.CreateInternalRawClientPlans(), relativePath);

    private static string EmitSource(IReadOnlyList<ClientPlan> plans, string relativePath) =>
        Encoding.UTF8.GetString(ClientEmitter
            .Emit(plans, EmitterPlanFixture.Create().Namespaces)
            .Single(source => string.Equals(source.RelativePath, relativePath, StringComparison.Ordinal))
            .Utf8Source.Span);
}
