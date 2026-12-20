using System.Reflection;
using OpenCode.Sdk.Tools.Generator.Emission;
using OpenCode.Sdk.Tools.Tests.Generator.Emission.Support;
using OpenCode.Sdk.Tools.Tests.Support;

namespace OpenCode.Sdk.Tools.Tests.Generator.Emission;

/// <summary>
/// A query string enum of one value is a generated extensible enum like any other query string enum: the
/// route writes its spelling, leaves the key off when it is unset, and refuses a default value.
/// </summary>
public sealed class QueryEnumWireValueEmitterTests
{
    private const string EnumTypeName = "OpenCode.Sdk.Models.WidgetListRequestInclude";

    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Type_A_One_Value_Query_Enum_With_Its_One_Known_Spelling()
    {
        var sources = await EmitAsync();

        var enumSource = EmitterSnapshot.Create([sources.Single(static source => source.RelativePath.EndsWith("/WidgetListRequestInclude.cs", StringComparison.Ordinal))]);
        var request = EmitterSnapshot.Create([sources.Single(static source => source.RelativePath.EndsWith("/WidgetListRequest.cs", StringComparison.Ordinal))]);
        var routes = EmitterSnapshot.Create([sources.Single(static source => source.RelativePath.EndsWith("OpenCodeRoutes.Widgets.cs", StringComparison.Ordinal))]);
        await Assert.That(enumSource).Contains("public const string Files = \"files\";");
        await Assert.That(enumSource).Contains("public static WidgetListRequestInclude Files { get; } = new(Values.Files);");
        await Assert.That(enumSource).Contains("public bool IsKnown => _value is Values.Files;");
        await Assert.That(request).Contains("public WidgetListRequestInclude? Include { get; init; }");
        await Assert.That(routes).Contains("query.AddText(\"include\", ToWireValue(request.Include));");
        await Assert.That(await GeneratedSourceCompiler.CompileWithSdkCoreAsync(sources)).IsEmpty();
    }

    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    [Arguments("files", "/api/widget?include=files")]
    [Arguments("all", "/api/widget?include=all")]
    [Arguments(null, "/api/widget")]
    public async Task Emit_Should_Write_A_One_Value_Query_Enum_As_The_Route_Builder_Writes_Query_Enums(string? spelling, string route)
    {
        var assembly = await GeneratedSourceCompiler.CompileAndLoadWithSdkCoreAsync(await EmitAsync());
        var enumType = assembly.GetType(EnumTypeName, throwOnError: true)!;
        var request = NewRequest(assembly);
        if (spelling is not null)
        {
            var value = spelling == "files"
                ? enumType.GetProperty("Files", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)
                : Activator.CreateInstance(enumType, spelling);
            request.GetType().GetProperty("Include")!.SetValue(request, value);
        }

        await Assert.That(RouteMethod(assembly).Invoke(null, [request])).IsEqualTo(route);
    }

    [Test]
    [ParallelLimiter<RoslynCompilationSlots>]
    public async Task Emit_Should_Refuse_A_Default_One_Value_Query_Enum()
    {
        var assembly = await GeneratedSourceCompiler.CompileAndLoadWithSdkCoreAsync(await EmitAsync());
        var request = NewRequest(assembly);
        request.GetType().GetProperty("Include")!.SetValue(request, Activator.CreateInstance(assembly.GetType(EnumTypeName, throwOnError: true)!));

        var exception = Assert.Throws<TargetInvocationException>(() => _ = RouteMethod(assembly).Invoke(null, [request]));

        await Assert.That(exception.InnerException).IsTypeOf<ArgumentException>();
        var refusal = (ArgumentException)exception.InnerException!;
        await Assert.That(refusal.Message).StartsWith("A default WidgetListRequestInclude has no wire value.");
        await Assert.That(refusal.ParamName).IsEqualTo("value");
    }

    private static Task<IReadOnlyList<GeneratedSource>> EmitAsync() => WidgetListEmissionScenario.EmitAsync(static operation =>
        operation.Parameter("include", "query", static schema => schema.Type("string").Enum("files")));

    private static object NewRequest(Assembly assembly) =>
        Activator.CreateInstance(assembly.GetType("OpenCode.Sdk.WidgetListRequest", throwOnError: true)!)
        ?? throw new InvalidOperationException("WidgetListRequest constructed null.");

    private static MethodInfo RouteMethod(Assembly assembly) =>
        assembly.GetType("OpenCode.Sdk.Internal.OpenCodeRoutes+Widgets", throwOnError: true)!
            .GetMethods(BindingFlags.Public | BindingFlags.Static).Single();
}
