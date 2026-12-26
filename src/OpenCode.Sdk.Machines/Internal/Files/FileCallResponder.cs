using System.Text.Json;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Internal.Messages;

namespace OpenCode.Sdk.Machines.Internal.Files;

/// <summary>Answers the server's file calls from the application's files, with the meaning of upstream's file contract.</summary>
internal sealed class FileCallResponder(MachineFiles files)
{
    /// <summary>The most that one answer can carry as base64, with room for the rest of the message.</summary>
    private const long MaxReadSize = (LinkFrame.MaxMessageSize - 4_096) / 4 * 3;

    /// <summary>What an entry of a list takes beside its name.</summary>
    private const int ListItemSize = 26;

    /// <summary>Whether the call changes something, so that the end of the connection must not interrupt it.</summary>
    public static bool IsChange(MachineRequest request) => request.Call is not ("stat" or "list" or "read");

    public async Task<ArraySegment<byte>> RespondAsync(MachineRequest request, CancellationToken cancellationToken)
    {
        var id = request.Request!.Value;
        try
        {
            return request.Call switch
            {
                "stat" => await DescribeAsync(id, request.Path, cancellationToken).ConfigureAwait(false),
                "list" => await ListAsync(id, request.Path, cancellationToken).ConfigureAwait(false),
                "read" => await ReadAsync(id, request, cancellationToken).ConfigureAwait(false),
                _ => await ChangeAsync(id, request, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return await NotFoundAsync(id).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return await MachineReply.FileErrorAsync(id, "failed", exception.Message).ConfigureAwait(false);
        }
    }

    private static Task<ArraySegment<byte>> NotFoundAsync(long id) => MachineReply.FileErrorAsync(id, "not_found", "The path does not exist on this machine.");

    private static string Kind(bool isDirectory) => isDirectory ? "directory" : "file";

    private async Task<ArraySegment<byte>> DescribeAsync(long id, string path, CancellationToken cancellationToken) =>
        await files.GetInfoAsync(path, cancellationToken).ConfigureAwait(false) is { } info
            ? await MachineReply.FileResultAsync(id, writer => WriteInfo(writer, info)).ConfigureAwait(false)
            : await NotFoundAsync(id).ConfigureAwait(false);

    private async Task<ArraySegment<byte>> ListAsync(long id, string path, CancellationToken cancellationToken)
    {
        switch (await files.GetInfoAsync(path, cancellationToken).ConfigureAwait(false))
        {
            case null:
                return await NotFoundAsync(id).ConfigureAwait(false);
            case { IsDirectory: false }:
                return await MachineReply.FileErrorAsync(id, "wrong_kind", "The path is a file.", Kind(isDirectory: false)).ConfigureAwait(false);
        }

        var items = new List<MachineFileItem>();
        var size = 0L;
        await foreach (var item in files.ListAsync(path, cancellationToken).ConfigureAwait(false))
        {
            // Measured here already, because a store can list without end.
            size += item.Name.Length + ListItemSize;
            if (size > LinkFrame.MaxMessageSize)
            {
                return await MachineReply.FileErrorAsync(id, "failed", "The folder has too many entries to send.").ConfigureAwait(false);
            }

            items.Add(item);
        }

        return await MachineReply.FileResultAsync(id, writer =>
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                writer.WriteStartObject();
                writer.WriteString("name", item.Name);
                writer.WriteString("type", Kind(item.IsDirectory));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }).ConfigureAwait(false);
    }

    private async Task<ArraySegment<byte>> ReadAsync(long id, MachineRequest request, CancellationToken cancellationToken)
    {
        var info = await files.GetInfoAsync(request.Path, cancellationToken).ConfigureAwait(false);
        switch (info)
        {
            case null:
                return await NotFoundAsync(id).ConfigureAwait(false);
            case { IsDirectory: true }:
                return await MachineReply.FileErrorAsync(id, "wrong_kind", "The path is a folder.", Kind(isDirectory: true)).ConfigureAwait(false);
        }

        var length = Math.Min(request.Length ?? long.MaxValue, Math.Max(0, info.Size - request.Offset));
        if (length > MaxReadSize)
        {
            return await MachineReply.FileErrorAsync(id, "failed", "The file is too large to read at once.").ConfigureAwait(false);
        }

        var content = length is 0 ? default : await ReadContentAsync(request, (int)length, cancellationToken).ConfigureAwait(false);
        return await MachineReply.FileResultAsync(id, writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("info");
            WriteInfo(writer, info);
            writer.WriteBase64String("bytes", content.AsSpan());
            writer.WriteEndObject();
        }).ConfigureAwait(false);
    }

    private async Task<ArraySegment<byte>> ReadContentAsync(MachineRequest request, int length, CancellationToken cancellationToken)
    {
        var stream = await files.OpenReadAsync(request.Path, request.Offset, cancellationToken).ConfigureAwait(false);
        try
        {
            var buffer = new byte[length];
            var filled = 0;
            int read;
            do
            {
                read = await stream.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
                filled += read;
            }
            while (read > 0 && filled < length);

            return new ArraySegment<byte>(buffer, 0, filled);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<ArraySegment<byte>> ChangeAsync(long id, MachineRequest request, CancellationToken cancellationToken)
    {
        // A store can change something before it looks at the token, such as a file that it opens for writing.
        cancellationToken.ThrowIfCancellationRequested();
        using var content = new MemoryStream(request.Content, writable: false);
        switch (request.Call)
        {
            case "write":
                await files.WriteAsync(request.Path, content, cancellationToken).ConfigureAwait(false);
                break;
            case "append":
                await files.AppendAsync(request.Path, content, cancellationToken).ConfigureAwait(false);
                break;
            case "remove":
                await files.DeleteAsync(request.Path, cancellationToken).ConfigureAwait(false);
                break;
            case "mkdir":
                await files.CreateDirectoryAsync(request.Path, cancellationToken).ConfigureAwait(false);
                break;
            case "move":
                await files.MoveAsync(request.Path, request.Destination, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException("This machine does not know the file call.");
        }

        return await MachineReply.FileResultAsync(id, static writer => writer.WriteNullValue()).ConfigureAwait(false);
    }

    /// <exception cref="InvalidOperationException">The size is negative. The server would end the link on such an answer.</exception>
    private static void WriteInfo(Utf8JsonWriter writer, MachineFileInfo info)
    {
        if (info.Size < 0)
        {
            throw new InvalidOperationException("The application gave a negative file size.");
        }

        writer.WriteStartObject();
        writer.WriteString("type", Kind(info.IsDirectory));
        writer.WriteNumber("size", info.Size);
        writer.WriteNumber("mtimeMs", info.LastModified?.ToUnixTimeMilliseconds() ?? 0);
        writer.WriteEndObject();
    }
}
