#if NET
using System.Diagnostics.CodeAnalysis;
using PublicApiGenerator;

namespace OpenCode.Sdk.Machines.Tests;

/// <summary>The Machines package's public surface against its reviewed baseline: a change to it is a diff of that file.</summary>
public sealed class PublicApiBaselineTests
{
    [Test]
    public async Task PublicApi_Should_Match_The_Reviewed_Baseline()
    {
        var api = typeof(OpenCodeMachine).Assembly.GeneratePublicApi(new ApiGeneratorOptions { IncludeAssemblyAttributes = false });
        var settings = new VerifySettings();
        settings.UseFileName("PublicApi");

        await Verify(string.Concat(api, "\n"), settings);
    }

    /// <summary>The mark is on the assembly, so that file does not show it. Without it a consumer would not learn that the feature can change.</summary>
    [Test]
    public async Task The_Package_Should_Be_Marked_As_Experimental()
    {
        var mark = typeof(OpenCodeMachine).Assembly.GetCustomAttributes(typeof(ExperimentalAttribute), inherit: false).Cast<ExperimentalAttribute>().Single();

        await Assert.That(mark.DiagnosticId).IsEqualTo("OPENCODE001");
    }
}
#endif
