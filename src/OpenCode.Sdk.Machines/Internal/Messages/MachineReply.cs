using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace OpenCode.Sdk.Machines.Internal.Messages;

/// <summary>Writes the machine's messages (upstream <c>core/src/machine/wire.ts</c>, <c>FromWorker</c>).</summary>
internal static class MachineReply
{
    /// <summary>
    /// Writes the first message. The files have paths of one form on every system, so it always names Linux. The ability
    /// makes the server ask before it runs a command, which gives the agent an answer that explains itself.
    /// </summary>
    public static Task<ArraySegment<byte>> HelloAsync() => WriteAsync(static writer =>
    {
        writer.WriteString("type", "hello");
        writer.WriteNumber("protocol", 3);
        writer.WriteString("os", "linux");
        writer.WriteString("arch", RuntimeInformation.ProcessArchitecture is Architecture.Arm64 ? "arm64" : "x64");
        writer.WriteString("home", "/");
        writer.WriteString("instance", Guid.NewGuid().ToString("N"));
        writer.WriteStartArray("processes");
        writer.WriteEndArray();
        writer.WriteStartArray("capabilities");
        writer.WriteStringValue("output-file");
        writer.WriteEndArray();
    });

    /// <summary>Writes the result of a file call.</summary>
    public static Task<ArraySegment<byte>> FileResultAsync(long request, Action<Utf8JsonWriter> writeResult) => WriteAsync(writer =>
    {
        writer.WriteString("type", "fs");
        writer.WriteNumber("req", request);
        writer.WriteBoolean("ok", value: true);
        writer.WritePropertyName("result");
        writeResult(writer);
    });

    /// <summary>Writes why a file call failed. The kind <c>wrong_kind</c> also names what the path is instead.</summary>
    public static Task<ArraySegment<byte>> FileErrorAsync(long request, string kind, string message, string? actual = null) => WriteAsync(writer =>
    {
        writer.WriteString("type", "fs");
        writer.WriteNumber("req", request);
        writer.WriteBoolean("ok", value: false);
        writer.WriteStartObject("error");
        writer.WriteString("kind", kind);
        writer.WriteString("message", message);
        if (actual is not null)
        {
            writer.WriteString("actual", actual);
        }

        writer.WriteEndObject();
    });

    /// <summary>Writes that a process cannot be started, joined or ended here.</summary>
    public static Task<ArraySegment<byte>> ProcessRefusedAsync(string processId, string request, string message) => WriteAsync(writer =>
    {
        writer.WriteString("type", "failed");
        writer.WriteString("id", processId);
        writer.WriteString("request", request);
        writer.WriteString("message", message);
    });

    /// <summary>Writes that a request of another kind is refused. Its answer has the type <paramref name="type"/>.</summary>
    public static Task<ArraySegment<byte>> RefusedAsync(string type, long request, string? processId, string message) => WriteAsync(writer =>
    {
        writer.WriteString("type", type);
        if (processId is not null)
        {
            writer.WriteString("id", processId);
        }

        writer.WriteNumber("req", request);
        writer.WriteBoolean("ok", value: false);
        writer.WriteString("message", message);
    });

    private static async Task<ArraySegment<byte>> WriteAsync(Action<Utf8JsonWriter> writeProperties)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new Utf8JsonWriter(buffer);
        await using (writer.ConfigureAwait(false))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }

        return MemoryMarshal.TryGetArray(buffer.WrittenMemory, out var message) ? message : new ArraySegment<byte>(buffer.WrittenSpan.ToArray());
    }
}
