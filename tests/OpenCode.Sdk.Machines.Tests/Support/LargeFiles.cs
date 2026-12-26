using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace OpenCode.Sdk.Machines.Tests.Support;

/// <summary>A store with one file that needs several frames, or that is never opened, and one folder with very long names.</summary>
internal sealed class LargeFiles : MachineFiles
{
    public const int EncodedSize = 200_000;
    public const string Folder = "/many";
    public const int NameLength = 1_024 * 1_024;
    public const int FolderSize = 200;

    private int _opened;
    private int _listed;

    public int Size { get; init; } = EncodedSize / 4 * 3;

    public bool Hangs { get; init; }

    /// <summary>Gets how many reads have opened the file.</summary>
    public int Opened => Volatile.Read(ref _opened);

    /// <summary>Gets how many entries of the folder were asked for.</summary>
    public int Listed => Volatile.Read(ref _listed);

    /// <summary>Gets a message for each read that hangs, and for each write.</summary>
    public Channel<bool> Entered { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>Gets what the application does when a read is interrupted.</summary>
    public Action? Interrupted { get; init; }

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken) => 
        new(path is Folder ? new MachineFileInfo { IsDirectory = true } : new MachineFileInfo { Size = Size });

    public override async IAsyncEnumerable<MachineFileItem> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        var name = new string('n', NameLength);
        while (_listed < FolderSize)
        {
            _ = Interlocked.Increment(ref _listed);
            yield return new MachineFileItem { Name = name };
        }
    }

    public override ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        _ = Entered.Writer.TryWrite(true);
        return default;
    }

    public override async ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken)
    {
        _ = Interlocked.Increment(ref _opened);
        if (Hangs)
        {
            using var registration = cancellationToken.Register(() => Interrupted?.Invoke());
            _ = Entered.Writer.TryWrite(true);
            _ = await Channel.CreateUnbounded<bool>().Reader.ReadAsync(cancellationToken);
        }

        return new MemoryStream(new byte[Size]);
    }
}
