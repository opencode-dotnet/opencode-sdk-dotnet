using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using OpenCode.Sdk.Machines;

namespace OpenCode.Sdk.Tests.Experimental.Support;

/// <summary>A store that an application could have: files in memory, all in one folder, for reading and writing.</summary>
internal sealed class MemoryFiles : MachineFiles
{
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken)
    {
        if (path is "/")
        {
            return new ValueTask<MachineFileInfo?>(new MachineFileInfo { IsDirectory = true });
        }

        return new ValueTask<MachineFileInfo?>(_files.TryGetValue(path, out var bytes) ? new MachineFileInfo { Size = bytes.Length } : null);
    }

    public override async IAsyncEnumerable<MachineFileItem> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (var file in _files.Keys)
        {
            yield return new MachineFileItem { Name = file[1..] };
        }
    }

    public override ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken) =>
        new(new MemoryStream(_files[path]) { Position = offset });

    public override async ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, 81_920, cancellationToken);
        _files[path] = buffer.ToArray();
    }
}
