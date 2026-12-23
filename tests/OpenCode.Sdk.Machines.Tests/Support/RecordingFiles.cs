using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace OpenCode.Sdk.Machines.Tests.Support;

/// <summary>A store of one folder with one file. It records each change, and holds a write until the test lets it go.</summary>
internal sealed class RecordingFiles : MachineFiles
{
    public const string Folder = "/docs";
    public const string File = "/docs/note.txt";
    public const string Content = "Hello from the archive";

    private readonly List<string> _changes = [];

    public IReadOnlyList<string> Changes => _changes;

    /// <summary>Gets a message for each write that has begun.</summary>
    public Channel<bool> Entered { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>Gets what a write waits for, together with its token.</summary>
    public Channel<bool>? Gate { get; init; }

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken) => new(path switch
    {
        Folder => new MachineFileInfo { IsDirectory = true },
        File => new MachineFileInfo { Size = Content.Length, LastModified = DateTimeOffset.FromUnixTimeMilliseconds(1_767_225_600_000) },
        _ => null,
    });

    public override async IAsyncEnumerable<MachineFileItem> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return new MachineFileItem { Name = "note.txt" };
        yield return new MachineFileItem { Name = "old", IsDirectory = true };
    }

    public override ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken) =>
        new(new MemoryStream(Encoding.UTF8.GetBytes(Content[(int)offset..])));

    public override async ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        _ = Entered.Writer.TryWrite(true);
        if (Gate is not null)
        {
            _ = await Gate.Reader.ReadAsync(cancellationToken);
        }

        await RecordAsync("write", path, content);
    }

    public override ValueTask AppendAsync(string path, Stream content, CancellationToken cancellationToken) => new(RecordAsync("append", path, content));

    public override ValueTask DeleteAsync(string path, CancellationToken cancellationToken) => Record($"delete {path}");

    public override ValueTask CreateDirectoryAsync(string path, CancellationToken cancellationToken) => Record($"create {path}");

    public override ValueTask MoveAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken) =>
        Record($"move {sourcePath} {destinationPath}");

    private async Task RecordAsync(string change, string path, Stream content)
    {
        using var reader = new StreamReader(content);
        await Record($"{change} {path} {await reader.ReadToEndAsync()}");
    }

    private ValueTask Record(string change)
    {
        _changes.Add(change);
        return default;
    }
}
