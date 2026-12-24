namespace OpenCode.Sdk.Internal;

/// <summary>
/// Frames one response body stream into server-sent events. The seam the stream plane
/// sequences through; plane tests substitute a scripted framer here.
/// </summary>
internal interface IEventStreamFramer
{
    /// <summary>Reads the body as an event stream; one enumeration frames one body.</summary>
    /// <param name="stream">The body.</param>
    /// <param name="onActivity">Runs after each read that brought bytes, also in the middle of a frame; <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public IAsyncEnumerable<ServerSentEvent> ReadAsync(Stream stream, Action? onActivity, CancellationToken cancellationToken);
}
