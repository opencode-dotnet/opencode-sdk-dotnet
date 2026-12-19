using System.Text.Json;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Serialization.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// The machine file ticket prints its URL masked with its expiry visible, directly and inside the
/// successful ticket response, and keeps the URL on the wire unchanged.
/// </summary>
public sealed class MachineFileTests
{
    [Test]
    public async Task MachineFileTicket_Should_Mask_The_Url_And_Show_The_Expiry()
    {
        var printed = Ticket().ToString();

        await Assert.That(printed).IsEqualTo("MachineFileTicket { Url = [REDACTED], Expires = 1765000000000 }");
        await Assert.That(printed).DoesNotContain(MachineFileWireData.TicketSentinel);
    }

    [Test]
    public async Task ExperimentalMachineFileTicketResponse_Should_Print_The_Url_Masked()
    {
        var response = new ExperimentalMachineFileTicketResponse { Status = 200, MachineFileTicket = Ticket() };

        await Assert.That(response.MachineFileTicket.Url).IsEqualTo(MachineFileWireData.Url);
        await Assert.That(response.MachineFileTicket.Expires).IsEqualTo(MachineFileWireData.Expires);
        var printed = response.ToString();
        await Assert.That(printed).IsEqualTo(
            "ExperimentalMachineFileTicketResponse { Status = 200, IsError = False, Error = , MachineFileTicket = MachineFileTicket { Url = [REDACTED], Expires = 1765000000000 } }");
        await Assert.That(printed).DoesNotContain(MachineFileWireData.TicketSentinel);
    }

    [Test]
    public async Task MachineFileTicket_Should_Keep_The_Url_On_The_Wire()
    {
        var ticket = JsonSerializer.Deserialize(MachineFileWireData.Ticket, OpenCodeJsonContext.Default.MachineFileTicket)!;

        await Assert.That(ticket.Url).IsEqualTo(MachineFileWireData.Url);
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(ticket, OpenCodeJsonContext.Default.MachineFileTicket));
        await Assert.That(written.RootElement.GetProperty("url").GetString()).IsEqualTo(MachineFileWireData.Url);
    }

    private static MachineFileTicket Ticket() => new() { Url = MachineFileWireData.Url, Expires = MachineFileWireData.Expires };
}
