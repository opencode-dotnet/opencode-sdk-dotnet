using System.Text.Json;

namespace OpenCode.Sdk.Machines.Internal.Messages;

/// <summary>
/// One message of the server (upstream <c>core/src/machine/wire.ts</c>, <c>ToWorker</c>), with the fields that this
/// machine needs. A message that cannot be read ends the link, as upstream.
/// </summary>
internal sealed class MachineRequest
{
    private static readonly string[] OtherTypes =
    [
        "start", "stdin", "attach", "kill", "release", "update", "hello-refused", "peer-accept", "peer-connect", "peer-receive", "peer-send",
        "peer-allow", "peer-forward", "peer-revoke", "peer-close",
    ];

    private static readonly string[] Calls = ["stat", "list", "read", "write", "append", "remove", "mkdir", "move"];

    public required string Type { get; init; }

    /// <summary>Gets the number that the answer repeats; not every message has one.</summary>
    public long? Request { get; init; }

    /// <summary>Gets the process that the message is about.</summary>
    public string? ProcessId { get; init; }

    public string? Call { get; init; }

    public string Path { get; init; } = string.Empty;

    public string Destination { get; init; } = string.Empty;

    public long Offset { get; init; }

    /// <summary>Gets how much to read, or <see langword="null"/> for the whole file.</summary>
    public long? Length { get; init; }

    public byte[] Content { get; init; } = [];

    /// <summary>Reads a message and copies all of it, because its memory is used again for the next one.</summary>
    /// <exception cref="OpenCodeTransportException">The message is not one that a server sends.</exception>
    public static MachineRequest Read(ArraySegment<byte> message)
    {
        try
        {
            using var document = JsonDocument.Parse(message.AsMemory());
            var root = document.RootElement;
            var type = root.GetProperty("type").GetString();
            if (type is "fs")
            {
                return ReadFileCall(root);
            }

            return new MachineRequest
            {
                Type = Array.IndexOf(OtherTypes, type) >= 0 ? type! : throw new FormatException("The message has no known type."),
                Request = root.TryGetProperty("req", out var request) || NeedsNumber(type!) ? ReadNumber(request) : null,
                ProcessId = root.TryGetProperty("id", out var process) || NeedsProcess(type!) ? ReadText(process) : null,
            };
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // Not the text itself: a file's content can be in it.
            throw new OpenCodeTransportException("The opencode server sent a machine message that cannot be read.", exception);
        }
    }

    private static MachineRequest ReadFileCall(JsonElement root)
    {
        var call = root.GetProperty("call").GetString();
        var range = root.TryGetProperty("range", out var value) && value.ValueKind is JsonValueKind.Object ? value : (JsonElement?)null;
        return new MachineRequest
        {
            Type = "fs",
            Request = ReadNumber(root.GetProperty("req")),
            Call = Array.IndexOf(Calls, call) >= 0 ? call! : throw new FormatException("The file call is not known."),
            Path = ReadText(root.GetProperty(call is "move" ? "from" : "path")),
            Destination = call is "move" ? ReadText(root.GetProperty("to")) : string.Empty,
            Offset = range is { } start ? ReadNumber(start.GetProperty("offset")) : 0,
            Length = range is { } piece ? ReadNumber(piece.GetProperty("length")) : null,
            Content = call is "write" or "append" ? root.GetProperty("bytes").GetBytesFromBase64() : [],
        };
    }

    private static bool NeedsNumber(string type) => type is "stdin" || type.StartsWith("peer-", StringComparison.Ordinal);

    private static bool NeedsProcess(string type) => type is "start" or "stdin" or "attach" or "kill" or "release";

    private static string ReadText(JsonElement value) => value.GetString() ?? throw new FormatException("The text is missing.");

    private static long ReadNumber(JsonElement value) =>
        value.GetInt64() is var number and >= 0 ? number : throw new FormatException("The number is negative.");
}
