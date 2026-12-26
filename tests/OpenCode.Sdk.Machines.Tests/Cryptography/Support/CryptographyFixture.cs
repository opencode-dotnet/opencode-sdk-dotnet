using System.Text.Json;

namespace OpenCode.Sdk.Machines.Tests.Cryptography.Support;

/// <summary>
/// Cases with their right answers from somebody else: Project Wycheproof's (<c>testvectors_v1</c> at
/// <c>cb2308fa39a7451e03405ef4796d62dc9924d82d</c>, unchanged), the RFC's own examples, and random ones that
/// <c>tools/oracles/link-cryptography.ts</c> let Bun compute.
/// </summary>
internal static class CryptographyFixture
{
    public static async Task<JsonDocument> LoadAsync(string name)
    {
        using var stream = typeof(CryptographyFixture).Assembly.GetManifestResourceStream("OpenCode.Sdk.Machines.Tests.Fixtures." + name)
            ?? throw new ArgumentException($"Embedded fixture '{name}' was not found.", nameof(name));
        return await JsonDocument.ParseAsync(stream);
    }

    public static byte[] Bytes(this JsonElement item, string property) => Convert.FromHexString(item.Text(property));

    public static string Text(this JsonElement item, string property) => item.GetProperty(property).GetString()!;
}
