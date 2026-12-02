using System.IO.Abstractions;
using OpenCode.Sdk.Internal;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// The test implementation of the SDK's background-service filesystem seam: every member forwards
/// to the injected <see cref="IFileSystem"/>, so <c>MockFileSystem</c> stands in at levels 1-2 and
/// <c>RealFileSystem</c> at level 3 and the repository keeps one filesystem double. It makes no
/// file-mode claim; the shipped implementation's mode behavior is proven against the real
/// filesystem by its own tests.
/// </summary>
internal sealed class TestablyServiceFileSystem(IFileSystem fileSystem) : IServiceFileSystem
{
    private const int CopyBufferSize = 4096;

    public void CreateDirectory(string path) => fileSystem.Directory.CreateDirectory(path);

    public async Task WriteOwnerOnlyAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = fileSystem.FileStream.New(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public bool Exists(string path)
    {
        try
        {
            _ = fileSystem.File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    public async Task<byte[]?> TryReadAllBytesAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAllBytesUnlessMissingAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The seam's contract: a missing or unreadable file is absent state.
            return null;
        }
    }

    public async Task<byte[]?> ReadAllBytesUnlessMissingAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var opened = false;
        try
        {
            using var stream = fileSystem.FileStream.New(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            opened = true;
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, CopyBufferSize, cancellationToken).ConfigureAwait(false);
            return buffer.ToArray();
        }
        catch (Exception exception) when (!opened && exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public async Task<bool> TryCreateExclusiveAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (fileSystem.File.Exists(path))
        {
            return false;
        }

        using var stream = fileSystem.FileStream.New(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public bool TryDelete(string path)
    {
        if (!fileSystem.File.Exists(path))
        {
            return false;
        }

        fileSystem.File.Delete(path);
        return true;
    }

    public void Rename(string source, string destination)
    {
        // The netstandard2.0 Testably asset has only the two-argument Move, so the adapter uses the
        // same delete-then-move arm the shipped downlevel implementation does; it makes no
        // atomicity claim, matching its existing no-file-mode-claim posture.
        if (fileSystem.File.Exists(destination))
        {
            fileSystem.File.Delete(destination);
        }

        fileSystem.File.Move(source, destination);
    }
}
