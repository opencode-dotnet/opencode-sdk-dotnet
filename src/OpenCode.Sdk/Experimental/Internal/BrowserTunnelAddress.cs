namespace OpenCode.Sdk.Internal;

/// <summary>Upstream's rule for the address of a stream.</summary>
internal static class BrowserTunnelAddress
{
    /// <summary>Refuses an address that the server cannot read. It ends a whole tunnel over one.</summary>
    public static void Check(string host, int port)
    {
        if (host.Length is 0 or > BrowserTunnelLimits.MaxHostLength || !host.All(IsHostCharacter))
        {
            throw new ArgumentException($"'{host}' is not a host name or an IP address in ASCII.", nameof(host));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
    }

    private static bool IsHostCharacter(char character) =>
        character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or ':' or '%' or '-';
}
