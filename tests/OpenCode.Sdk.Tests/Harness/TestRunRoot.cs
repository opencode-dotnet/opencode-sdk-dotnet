using System.Collections.Concurrent;
using System.IO.Abstractions;
using System.Text;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// An isolated per-run directory, deleted on dispose, or at the end of the session when a server that is just ending still holds
/// a file in it. <see cref="TestRunRootLocation"/> decides where it lives.
/// </summary>
internal sealed class TestRunRoot : IDisposable
{
    /// <summary>
    /// Short on purpose: the run root is the prefix of every path the server and git build beneath
    /// it, and Windows path limits are counted from here.
    /// </summary>
    private const int IdentifierLength = 12;

    private const int LogTailLines = 40;

    private static readonly ConcurrentQueue<TestRunRoot> Held = [];

    private readonly IFileSystem _fileSystem;

    public TestRunRoot(IFileSystem fileSystem, TestRunRootLocation? location = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        Path = fileSystem.Path.Combine(
            (location ?? TestRunRootLocation.ForCurrentProcess(fileSystem)).Resolve(),
            Guid.NewGuid().ToString("N")[..IdentifierLength]);
        _ = fileSystem.Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string CreateSubdirectory(string name)
    {
        var directory = _fileSystem.Path.Combine(Path, name);
        _ = _fileSystem.Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>The final lines of the newest log of the server that ran in this root, the evidence a failed wait leaves.</summary>
    public async Task<string> ServerLogTailAsync()
    {
        var logDirectory = _fileSystem.Path.Combine(Path, "data", "opencode", "log");
        var newest = _fileSystem.Directory.Exists(logDirectory)
            ? _fileSystem.Directory.GetFiles(logDirectory, "*.log").OrderByDescending(_fileSystem.File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (newest is null)
        {
            return "No server log under " + logDirectory;
        }

        using var stream = _fileSystem.FileStream.New(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = (await reader.ReadToEndAsync().ConfigureAwait(false)).Split('\n');
        return "Server log tail (" + newest + "):" + Environment.NewLine
            + string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - LogTailLines)));
    }

    public void Dispose()
    {
        if (!BestEffortDelete.TryDeleteTree(_fileSystem, Path))
        {
            Held.Enqueue(this);
        }
    }

    /// <summary>Tries the directories again that could not be deleted. At the end of the session no server holds them any more.</summary>
    /// <returns>The directories that are still there.</returns>
    public static IReadOnlyList<string> DeleteHeld() =>
        [.. Held.Where(static root => root._fileSystem.Directory.Exists(root.Path) && !BestEffortDelete.TryDeleteTree(root._fileSystem, root.Path))
            .Select(static root => root.Path)];
}
