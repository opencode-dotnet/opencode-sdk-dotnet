namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>The two outputs of one key derivation. A class, not a record: a record would print the keys' type and members.</summary>
internal sealed class LinkKeys(byte[] first, byte[] second)
{
    public byte[] First { get; } = first;

    public byte[] Second { get; } = second;
}
