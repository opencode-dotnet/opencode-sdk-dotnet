namespace OpenCode.Sdk.Tests.Serialization.Support;

/// <summary>A machine-file read path and ticket full of reserved characters, and upstream's two 401 bodies.</summary>
internal static class MachineFileReadWireData
{
    public const string MachinePath = "a b+c/d&e=f%g?h";

    public const string Ticket = "t k+1/2&x=y%z?w";

    public const string FileText = "machine-file-bytes";

    public const string TicketRefused = """{"_tag":"UnauthorizedError","message":"File ticket is invalid, expired or for another path"}""";

    public const string CredentialsRequired = """{"_tag":"UnauthorizedError","message":"Authentication required"}""";
}
