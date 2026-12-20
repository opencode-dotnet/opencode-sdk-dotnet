using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// The OAuth complete request prints its code masked as authorization material when the code is
/// set, prints an absent or null code empty, and keeps the code's three wire states unchanged.
/// </summary>
public sealed class IntegrationOAuthTests
{
    private const string EmptyPrint = "IntegrationOAuthCompleteRequest { Code = , Location =  }";

    private const string MaskedPrint = "IntegrationOAuthCompleteRequest { Code = [REDACTED], Location =  }";

    [Test]
    public async Task IntegrationOAuthCompleteRequest_Should_Print_An_Absent_Code_Empty()
    {
        await Assert.That(new IntegrationOAuthCompleteRequest().ToString()).IsEqualTo(EmptyPrint);
    }

    [Test]
    public async Task IntegrationOAuthCompleteRequest_Should_Print_A_Null_Code_Empty()
    {
        var request = new IntegrationOAuthCompleteRequest { Code = Optional<string?>.Null };

        await Assert.That(request.ToString()).IsEqualTo(EmptyPrint);
    }

    [Test]
    public async Task IntegrationOAuthCompleteRequest_Should_Mask_An_Empty_Code()
    {
        var request = new IntegrationOAuthCompleteRequest { Code = string.Empty };

        await Assert.That(request.ToString()).IsEqualTo(MaskedPrint);
    }

    [Test]
    public async Task IntegrationOAuthCompleteRequest_Should_Mask_The_Code()
    {
        var printed = new IntegrationOAuthCompleteRequest { Code = IntegrationOAuthWireData.CodeSentinel }.ToString();

        await Assert.That(printed).IsEqualTo(MaskedPrint);
        await Assert.That(printed).DoesNotContain(IntegrationOAuthWireData.CodeSentinel);
    }

    [Test]
    public async Task IntegrationOAuthCompleteRequest_Should_Keep_The_Code_Tri_State_On_The_Wire()
    {
        await AssertWrites(new IntegrationOAuthCompleteRequest(), IntegrationOAuthWireData.AbsentCode);
        await AssertWrites(new IntegrationOAuthCompleteRequest { Code = Optional<string?>.Null }, IntegrationOAuthWireData.NullCode);
        await AssertWrites(new IntegrationOAuthCompleteRequest { Code = string.Empty }, IntegrationOAuthWireData.EmptyCode);
        await AssertWrites(new IntegrationOAuthCompleteRequest { Code = IntegrationOAuthWireData.CodeSentinel }, IntegrationOAuthWireData.SetCode);
    }

    private static async Task AssertWrites(IntegrationOAuthCompleteRequest request, string expectedJson)
    {
        var writtenJson = JsonSerializer.Serialize(request, OpenCodeJsonContext.Default.IntegrationOAuthCompleteRequest);
        using var expected = JsonDocument.Parse(expectedJson);
        using var written = JsonDocument.Parse(writtenJson);
        await Assert.That(written.RootElement).IsEqualTo(expected.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals))
            .Because($"expected JSON: {expectedJson}; actual JSON: {writtenJson}");
    }
}
