using System.Diagnostics.CodeAnalysis;

namespace OpenCode.Sdk;

/// <summary>Names the browser whose tunnel is opened: one that the application has already attached to a session.</summary>
[Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
public sealed record BrowserTunnelOptions
{
    /// <summary>Gets the session that the browser is attached to.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the connection ID that the application chose when it attached the browser.</summary>
    public required string ConnectionId { get; init; }

    /// <summary>Gets the location of the session; the client's own location applies when this is null.</summary>
    public LocationSelector? Location { get; init; }
}
