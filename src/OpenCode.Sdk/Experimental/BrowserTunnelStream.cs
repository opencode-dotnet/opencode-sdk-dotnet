using System.Diagnostics.CodeAnalysis;

namespace OpenCode.Sdk;

/// <summary>
/// One network connection that the opencode server made on its side, as a stream. Reading returns 0 once the other
/// side has sent everything, and <see cref="CompleteWritesAsync"/> tells the other side the same.
/// </summary>
/// <remarks>
/// It is asynchronous only: <c>Read</c> and <c>Write</c> throw. One read and one write may run at the same time, but not
/// two writes. A write ends when its bytes are on their way, and waits while the other side takes no more. Disposing the
/// stream before both sides are finished tells the server to drop the connection, so complete the writes first when
/// everything has to arrive. A broken connection throws <see cref="IOException"/>. When the server does not offer the
/// tunnel's WebSocket, a write or <see cref="CompleteWritesAsync"/> that is canceled while it runs breaks the connection.
/// </remarks>
[Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
public abstract class BrowserTunnelStream : Stream
{
    /// <summary>Says that no more bytes will be written. Reading goes on.</summary>
    /// <param name="cancellationToken">Ends only the waiting; the end of the writes is still sent.</param>
    /// <returns>A task that ends when the end of the writes is on its way behind every written byte.</returns>
    /// <exception cref="InvalidOperationException">A write is still running.</exception>
    /// <exception cref="IOException">The connection is broken.</exception>
    /// <exception cref="ObjectDisposedException">The stream was disposed.</exception>
    public abstract Task CompleteWritesAsync(CancellationToken cancellationToken = default);
}
