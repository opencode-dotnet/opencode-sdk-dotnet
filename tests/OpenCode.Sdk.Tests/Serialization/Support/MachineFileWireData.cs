namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>A machine file ticket body whose server-relative URL carries a synthetic ticket sentinel.</summary>
internal static class MachineFileWireData
{
    public const string TicketSentinel = "tkt-synthetic-machine-file";

    public const string Url = "/api/experimental/machine/file/read?path=%2Fwork%2Fnotes.txt&ticket=" + TicketSentinel;

    public const long Expires = 1765000000000;

    public const string Ticket = "{\"url\":\"" + Url + "\",\"expires\":1765000000000}";
}
