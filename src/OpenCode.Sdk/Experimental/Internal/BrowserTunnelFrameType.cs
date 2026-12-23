namespace OpenCode.Sdk.Internal;

/// <summary>The wire's frame types, and <see cref="Malformed"/> for a message that is none of them.</summary>
internal enum BrowserTunnelFrameType : byte
{
    Malformed = 0,
    Open = 1,
    Opened = 2,
    Data = 3,
    WindowUpdate = 4,
    Finish = 5,
    Reset = 6,
    Ping = 7,
    Pong = 8,
    GoAway = 9,
}
