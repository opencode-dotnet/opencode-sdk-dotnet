using System.Threading.Channels;

namespace OpenCode.Sdk.Machines.Tests.Support;

/// <summary>A store of one file that a write empties before it looks at its token. A slow write holds the machine while it closes.</summary>
internal sealed class EmptyingFiles : MachineFiles, IDisposable
{
    public const string Slow = "/slow";

    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    public string Content { get; private set; } = "old";

    /// <summary>Gets a message once the slow write has begun.</summary>
    public Channel<bool> Entered { get; } = Channel.CreateUnbounded<bool>();

    /// <summary>Gets a message once the machine has canceled the changes. It goes on closing after <see cref="Release"/>.</summary>
    public Channel<bool> Canceled { get; } = Channel.CreateUnbounded<bool>();

    public ManualResetEventSlim Release { get; } = new();

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken) => new((MachineFileInfo?)null);

    public override IAsyncEnumerable<MachineFileItem> ListAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken) => throw new NotSupportedException();

    public override async ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        if (path is Slow)
        {
            // The last registration runs first, so this one holds the machine before the wait ends.
            var hanging = Channel.CreateUnbounded<bool>().Reader.ReadAsync(cancellationToken).AsTask();
            using var registration = cancellationToken.Register(() =>
            {
                _ = Canceled.Writer.TryWrite(true);
                _ = Release.Wait(HangGuard);
            });
            _ = Entered.Writer.TryWrite(true);
            _ = await hanging;
        }

        Content = string.Empty;
        using var reader = new StreamReader(content);
        cancellationToken.ThrowIfCancellationRequested();
        Content = await reader.ReadToEndAsync();
    }

    public void Dispose() => Release.Dispose();
}
