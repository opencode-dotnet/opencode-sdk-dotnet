using System.Threading.Channels;

namespace OpenCode.Sdk.Machines.Tests.Support;

/// <summary>A store with one file that needs several frames, or that is never opened.</summary>
internal sealed class LargeFiles : MachineFiles
{
    public const int EncodedSize = 200_000;

    public int Size { get; init; } = EncodedSize / 4 * 3;

    public bool Hangs { get; init; }

    /// <summary>Gets a message for each read that hangs.</summary>
    public Channel<bool> Entered { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>Gets what the application does when a read is interrupted.</summary>
    public Action? Interrupted { get; init; }

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken) => new(new MachineFileInfo { Size = Size });

    public override IAsyncEnumerable<MachineFileItem> ListAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override async ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken)
    {
        if (Hangs)
        {
            using var registration = cancellationToken.Register(() => Interrupted?.Invoke());
            _ = Entered.Writer.TryWrite(true);
            _ = await Channel.CreateUnbounded<bool>().Reader.ReadAsync(cancellationToken);
        }

        return new MemoryStream(new byte[Size]);
    }
}
