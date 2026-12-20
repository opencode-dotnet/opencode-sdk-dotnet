using System.Net;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// The machine-file read request prints its ticket masked and its path visible, the wire keeps
/// both, and the request printer claims nothing about server error text.
/// </summary>
public sealed class MachineFileReadTests
{
    [Test]
    public async Task ExperimentalMachineFileReadRequest_Should_Mask_The_Ticket()
    {
        var printed = Request(MachineFileReadWireData.Ticket).ToString();

        await Assert.That(printed).IsEqualTo("ExperimentalMachineFileReadRequest { Path = a b+c/d&e=f%g?h, Ticket = [REDACTED] }");
        await Assert.That(printed).DoesNotContain(MachineFileReadWireData.Ticket);
    }

    [Test]
    public async Task ExperimentalMachineFileReadRequest_Should_Print_An_Absent_Ticket_Empty()
    {
        var printed = Request(null).ToString();

        await Assert.That(printed).IsEqualTo("ExperimentalMachineFileReadRequest { Path = a b+c/d&e=f%g?h, Ticket =  }");
    }

    [Test]
    public async Task ReadMachineFileAsync_Should_Send_The_Path_And_Ticket_Escaped()
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, MachineFileReadWireData.FileText);

        _ = await scenario.Client.Experimental.ReadMachineFileAsync(Request(MachineFileReadWireData.Ticket));

        var recorded = scenario.Requests.Single();
        await Assert.That(recorded.Method).IsEqualTo(HttpMethod.Get);
        await Assert.That(recorded.RequestUri!.PathAndQuery)
            .IsEqualTo("/api/experimental/machine/file/read?path=a%20b%2Bc%2Fd%26e%3Df%25g%3Fh&ticket=t%20k%2B1%2F2%26x%3Dy%25z%3Fw");
    }

    [Test]
    public async Task ReadMachineFileAsync_Should_Send_No_Ticket_Key_Without_A_Ticket()
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, MachineFileReadWireData.FileText);

        _ = await scenario.Client.Experimental.ReadMachineFileAsync(Request(null));

        var recorded = scenario.Requests.Single();
        await Assert.That(recorded.Method).IsEqualTo(HttpMethod.Get);
        await Assert.That(recorded.RequestUri!.PathAndQuery).IsEqualTo("/api/experimental/machine/file/read?path=a%20b%2Bc%2Fd%26e%3Df%25g%3Fh");
    }

    [Test]
    [Arguments(
        MachineFileReadWireData.TicketRefused,
        true,
        "UnauthorizedError { Tag = UnauthorizedError, Message = File ticket is invalid, expired or for another path }")]
    [Arguments(MachineFileReadWireData.CredentialsRequired, false, "UnauthorizedError { Tag = UnauthorizedError, Message = Authentication required }")]
    public async Task ReadMachineFileAsync_Should_Throw_The_Unauthorized_Error_The_Server_Sends(
        string body, bool withTicket, string printed)
    {
        using var scenario = ContractScenario.Responding(HttpStatusCode.Unauthorized, body);
        var request = Request(withTicket ? MachineFileReadWireData.Ticket : null);

        var exception = await Assert.That(async () => _ = await scenario.Client.Experimental.ReadMachineFileAsync(request))
            .Throws<OpenCodeApiException>();

        await Assert.That(exception!.Status).IsEqualTo(401);
        await Assert.That(exception.Error).IsTypeOf<UnauthorizedError>();
        await Assert.That(exception.Error!.ToString()).IsEqualTo(printed);
    }

    private static ExperimentalMachineFileReadRequest Request(string? ticket) =>
        new() { Path = MachineFileReadWireData.MachinePath, Ticket = ticket };
}
