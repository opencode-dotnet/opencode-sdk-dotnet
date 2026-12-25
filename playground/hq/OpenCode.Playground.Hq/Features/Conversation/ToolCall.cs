using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Playground.Hq.Features.Conversation;

/// <summary>
/// One tool call as upstream's terminal UI shows it: its state, name and simple arguments, its error, and for a script
/// ("execute") the calls that the script made, in the server's order.
/// </summary>
public sealed record ToolCall(string AssistantMessageId, string Id, string Name, string Status = "running", string Arguments = "", string? Error = null)
{
    private const string Script = "execute";

    /// <summary>Gets the calls that a script made.</summary>
    public IReadOnlyList<ToolCall> Calls { get; init; } = [];

    internal static ToolCall FromStored(string assistantMessageId, SessionMessageAssistantTool tool)
    {
        var call = new ToolCall(assistantMessageId, tool.Id, tool.Name);
        return tool.State switch
        {
            SessionMessageToolStateRunning running => call.WithInput(running.Input).WithMetadata(running.Metadata),
            SessionMessageToolStateCompleted completed => call.WithInput(completed.Input).Complete(completed.Metadata, completed.Content),
            SessionMessageToolStateError failed => call.WithInput(failed.Input).WithMetadata(failed.Metadata) with { Status = "error", Error = failed.Error.Message },
            _ => call,
        };
    }

    internal ToolCall WithInput(IEnumerable<KeyValuePair<string, JsonElement>> input) => Name == Script ? this : this with { Arguments = Summarize(input) };

    internal ToolCall WithMetadata(IReadOnlyDictionary<string, JsonElement>? metadata) =>
        metadata?.TryGetValue("toolCalls", out var calls) == true && calls.ValueKind == JsonValueKind.Array
            ? this with { Calls = [.. calls.EnumerateArray().Select(FromScript).OfType<ToolCall>()] } : this;

    /// <summary>Reads one call of a script. As in upstream, one without a name or a known state is skipped.</summary>
    private static ToolCall? FromScript(JsonElement call) =>
        call.ValueKind == JsonValueKind.Object && call.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.String
        && call.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
        && status.GetString() is "running" or "completed" or "error" or "interrupted"
            ? new ToolCall("", "", tool.GetString()!, status.GetString()!, InputOf(call)) : null;

    private static string InputOf(JsonElement call) => call.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object
        ? Summarize(input.EnumerateObject().Select(static entry => KeyValuePair.Create(entry.Name, entry.Value))) : "";

    /// <summary>Ends the call. The server also completes a script that broke; its metadata says so, and its output says why.</summary>
    internal ToolCall Complete(IReadOnlyDictionary<string, JsonElement>? metadata, IEnumerable<IToolContent> content) =>
        metadata?.TryGetValue("error", out var error) == true && error.ValueKind == JsonValueKind.True
            ? WithMetadata(metadata) with { Status = "error", Error = string.Join('\n', content.OfType<ToolTextContent>().Select(static part => part.Text)) }
            : WithMetadata(metadata) with { Status = "completed" };

    private static string Summarize(IEnumerable<KeyValuePair<string, JsonElement>> input)
    {
        var simple = input.Where(static entry => entry.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            .Select(static entry => $"{entry.Key}={(entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : entry.Value.GetRawText())}").ToArray();
        return simple.Length == 0 ? "" : $" [{string.Join(", ", simple)}]";
    }
}
