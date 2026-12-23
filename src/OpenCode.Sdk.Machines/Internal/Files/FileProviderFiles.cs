using System.Runtime.CompilerServices;
using Microsoft.Extensions.FileProviders;

namespace OpenCode.Sdk.Machines.Internal.Files;

/// <summary>Lends the files of an <see cref="IFileProvider"/>, which is synchronous and only reads.</summary>
internal sealed class FileProviderFiles(IFileProvider provider) : MachineFiles
{
    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken)
    {
        var file = provider.GetFileInfo(path);
        if (file.Exists && !file.IsDirectory)
        {
            return new ValueTask<MachineFileInfo?>(new MachineFileInfo { Size = file.Length, LastModified = file.LastModified });
        }

        // A provider does not have to know a folder as a file, so a folder is what can be listed.
        return new ValueTask<MachineFileInfo?>(provider.GetDirectoryContents(path).Exists ? new MachineFileInfo { IsDirectory = true } : null);
    }

    public override async IAsyncEnumerable<MachineFileItem> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var entry in provider.GetDirectoryContents(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new MachineFileItem { Name = entry.Name, IsDirectory = entry.IsDirectory };
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    public override async ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken)
    {
        var stream = provider.GetFileInfo(path).CreateReadStream();
        try
        {
            await SkipAsync(stream, offset, cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task SkipAsync(Stream stream, long offset, CancellationToken cancellationToken)
    {
        if (stream.CanSeek)
        {
            _ = stream.Seek(offset, SeekOrigin.Begin);
            return;
        }

        var buffer = new byte[81_920];
        while (offset > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, offset)), cancellationToken).ConfigureAwait(false);
            if (read is 0)
            {
                return;
            }

            offset -= read;
        }
    }
}
