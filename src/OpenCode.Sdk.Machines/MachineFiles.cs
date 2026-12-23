using Microsoft.Extensions.FileProviders;
using OpenCode.Sdk.Machines.Internal.Files;

namespace OpenCode.Sdk.Machines;

/// <summary>
/// The files that an application lends to the sessions of an opencode server. Derive from it for files that are not on
/// a disk, such as documents in a database.
/// </summary>
/// <remarks>
/// <para>Paths are absolute, start with <c>/</c>, and arrive as the server sends them, <c>..</c> included. The server sets
/// no limits: what a path may reach is this class's decision.</para>
/// <para>Calls can overlap. To refuse one, throw: <see cref="FileNotFoundException"/> or
/// <see cref="DirectoryNotFoundException"/> says that the path does not exist, and every other exception that the call
/// failed. The agent sees that it failed, not always why. The exception's message goes to the server, so keep secrets out of it.</para>
/// </remarks>
public abstract class MachineFiles
{
    /// <summary>Lends the files of a provider, for reading only.</summary>
    /// <param name="provider">The provider, which the caller keeps and disposes of.</param>
    /// <returns>The files of the provider.</returns>
    public static MachineFiles From(IFileProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return new FileProviderFiles(provider);
    }

    /// <summary>Describes a file or folder.</summary>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Canceled when the connection ends.</param>
    /// <returns>The description, or <see langword="null"/> when the path does not exist.</returns>
    public abstract ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken);

    /// <summary>Lists what is directly in a folder. It is called only for a path that is a folder.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="cancellationToken">Canceled when the connection ends.</param>
    /// <returns>The entries, in any order.</returns>
    public abstract IAsyncEnumerable<MachineFileItem> ListAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a file for reading. It is called only for a path that is a file, and once for each piece of a large one.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="offset">The position of the first byte to return; it can be at or behind the end.</param>
    /// <param name="cancellationToken">Canceled when the connection ends.</param>
    /// <returns>A stream that starts at <paramref name="offset"/>. It is read at most as far as needed, then disposed of.</returns>
    public abstract ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken);

    /// <summary>Creates a file or replaces the whole of it, with the folders that are missing on the way.</summary>
    /// <remarks>The content has arrived completely when this is called. An interrupted connection never leaves half of it.</remarks>
    /// <param name="path">The file.</param>
    /// <param name="content">The new content, valid until the call ends.</param>
    /// <param name="cancellationToken">Canceled when the application closes the machine, not when the connection ends.</param>
    /// <returns>A task that ends with the change.</returns>
    /// <exception cref="NotSupportedException">The class does not override this method.</exception>
    public virtual ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken) => throw ReadOnly();

    /// <summary>Adds to the end of a file, and creates it when it does not exist.</summary>
    /// <remarks>opencode copies a large file in pieces: a write, then one call of this method for each further piece, then a move.</remarks>
    /// <param name="path">The file.</param>
    /// <param name="content">What to add, valid until the call ends.</param>
    /// <param name="cancellationToken">Canceled when the application closes the machine, not when the connection ends.</param>
    /// <returns>A task that ends with the change.</returns>
    /// <exception cref="NotSupportedException">The class does not override this method.</exception>
    public virtual ValueTask AppendAsync(string path, Stream content, CancellationToken cancellationToken) => throw ReadOnly();

    /// <summary>Deletes a file, or a folder with everything in it. A path that does not exist is not an error.</summary>
    /// <param name="path">The file or folder.</param>
    /// <param name="cancellationToken">Canceled when the application closes the machine, not when the connection ends.</param>
    /// <returns>A task that ends with the change.</returns>
    /// <exception cref="NotSupportedException">The class does not override this method.</exception>
    public virtual ValueTask DeleteAsync(string path, CancellationToken cancellationToken) => throw ReadOnly();

    /// <summary>Creates a folder, with the parents that are missing. A folder that exists is not an error.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="cancellationToken">Canceled when the application closes the machine, not when the connection ends.</param>
    /// <returns>A task that ends with the change.</returns>
    /// <exception cref="NotSupportedException">The class does not override this method.</exception>
    public virtual ValueTask CreateDirectoryAsync(string path, CancellationToken cancellationToken) => throw ReadOnly();

    /// <summary>
    /// Moves a file or folder, and replaces a file that is already there. When the destination is an existing folder, the
    /// source goes into it and keeps its name.
    /// </summary>
    /// <param name="sourcePath">The file or folder to move.</param>
    /// <param name="destinationPath">The new path, or an existing folder.</param>
    /// <param name="cancellationToken">Canceled when the application closes the machine, not when the connection ends.</param>
    /// <returns>A task that ends with the change.</returns>
    /// <exception cref="NotSupportedException">The class does not override this method.</exception>
    public virtual ValueTask MoveAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("This machine lends its files for reading only.");
}
