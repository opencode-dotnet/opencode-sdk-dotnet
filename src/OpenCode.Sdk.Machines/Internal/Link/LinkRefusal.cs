namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>The one failure of every refused handshake. As upstream, it does not say which step refused.</summary>
internal static class LinkRefusal
{
    private const string Message =
        "The opencode machine link was refused: the server did not prove the expected key, or it did not accept this machine.";

    public static OpenCodeTransportException Create() => new(Message);

    public static OpenCodeTransportException Create(Exception cause) => new(Message, cause);
}
