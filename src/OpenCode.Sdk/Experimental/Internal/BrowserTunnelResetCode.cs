namespace OpenCode.Sdk.Internal;

/// <summary>Why a stream or the whole tunnel ends, as the wire numbers it.</summary>
internal enum BrowserTunnelResetCode : ushort
{
    Cancelled = 0,
    ConnectFailed = 1,
    PolicyDenied = 2,
    LimitExceeded = 3,
    ProtocolError = 4,
    AttachmentClosed = 5,
    InternalError = 6,
}
