using System.Text.Json;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Tests.Link.Support;

/// <summary>
/// OpenCode's recorded handshake (<c>packages/core/test/fixture/link-v1-transcript.json</c>), and beside it messages
/// that OpenCode did not record. Those were computed with Node's cryptography, by a script that also reproduces the
/// recorded ones.
/// </summary>
internal sealed class RecordedLink : IDisposable
{
    private readonly JsonDocument _document;

    private RecordedLink(JsonDocument document) => _document = document;

    public static Task<RecordedLink> LoadAsync() => LoadAsync("link-v1-transcript.json");

    public static async Task<byte[]> LoadComputedAsync(string name)
    {
        using var computed = await LoadAsync("computed-messages.json");
        return computed.Output(name);
    }

    public byte[] Input(string name) => Convert.FromHexString(InputText(name));

    public string InputText(string name) => Text("inputs", name);

    public byte[] Output(string name) => Convert.FromHexString(Text("outputs", name));

    /// <summary>Creates the machine's side with the recorded keys, for the server the caller names.</summary>
    public LinkHandshake CreateHandshake(byte[] serverKey, bool paired = false) => new(serverKey,
        new MachineIdentity(Input("worker_seed")), paired ? null : Input("secret"),
        Input("worker_static"), Input("worker_ephemeral"));

    public void Dispose() => _document.Dispose();

    private static async Task<RecordedLink> LoadAsync(string name)
    {
        var stream = typeof(RecordedLink).Assembly.GetManifestResourceStream("OpenCode.Sdk.Machines.Tests.Fixtures.Link." + name)
            ?? throw new ArgumentException($"Embedded fixture '{name}' was not found.", nameof(name));
        using var reader = new StreamReader(stream);
        return new RecordedLink(JsonDocument.Parse(await reader.ReadToEndAsync()));
    }

    private string Text(string group, string name) => _document.RootElement.GetProperty(group).GetProperty(name).GetString()!;
}
