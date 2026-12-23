using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Harness;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Experimental;

/// <summary>The fixture holds what upstream's own <c>encodeFrame</c> writes, and upstream's <c>decodeFrame</c> refuses each broken frame.</summary>
public sealed class BrowserTunnelFrameTests
{
    private const ulong Token = 0x0102030405060708;

    private readonly JsonNode _wire = JsonNode.Parse(new FixtureLoader().LoadJson("Experimental.browser-tunnel-frames.json"))!;

    [Test]
    public async Task Encoder_Should_Write_The_Bytes_Upstream_Writes()
    {
        var encoder = new BrowserTunnelFrameEncoder(ArrayPool<byte>.Shared);

        await AssertBytesAsync("open", encoder.Open(0x01020304, "my-host.local", 5173));
        await AssertBytesAsync("data", encoder.Data(7, [1, 2, 3, 255]));
        await AssertBytesAsync("windowUpdate", encoder.WindowUpdate(7, 128 * 1024));
        await AssertBytesAsync("finish", encoder.Finish(7));
        await AssertBytesAsync("reset", encoder.Reset(7, BrowserTunnelResetCode.Cancelled));
        await AssertBytesAsync("ping", encoder.Heartbeat(BrowserTunnelFrameType.Ping, Token));
        await AssertBytesAsync("pong", encoder.Heartbeat(BrowserTunnelFrameType.Pong, Token));
        await AssertBytesAsync("goAway", encoder.GoAway(BrowserTunnelResetCode.AttachmentClosed, "replaced"));
    }

    [Test]
    public async Task Decoder_Should_Read_The_Bytes_Upstream_Writes()
    {
        var opened = Decode("opened");
        await Assert.That(opened.Type).IsEqualTo(BrowserTunnelFrameType.Opened);
        await Assert.That(opened.StreamId).IsEqualTo(7u);
        await Assert.That(opened.Window).IsEqualTo(1536 * 1024);
        await Assert.That(Decode("data").Data).IsEquivalentTo(new byte[] { 1, 2, 3, 255 }, CollectionOrdering.Matching);
        await Assert.That(Decode("windowUpdate").Window).IsEqualTo(128 * 1024);
        await Assert.That(Decode("finish").Type).IsEqualTo(BrowserTunnelFrameType.Finish);
        await Assert.That(Decode("reset").Reason).IsEqualTo("Browser tunnel stream was cancelled.");
        await Assert.That(Decode("resetWithReason").Reason).IsEqualTo("gesperrt – blocked");
        await Assert.That(Decode("ping").Token).IsEqualTo(Token);
        await Assert.That(Decode("pong").Type).IsEqualTo(BrowserTunnelFrameType.Pong);
        await Assert.That(Decode("goAway").Reason).IsEqualTo("replaced");
    }

    [Test]
    [Arguments("a short header", "010500000007000000")]
    [Arguments("another version", "02050000000700000000")]
    [Arguments("trailing bytes", "0105000000070000000000")]
    [Arguments("an oversized payload", "01030000000700010001")]
    [Arguments("data on stream 0", "0103000000000000000101")]
    [Arguments("a ping on a stream", "010700000001000000080102030405060708")]
    [Arguments("no credit", "0104000000070000000400000000")]
    [Arguments("too much credit", "0104000000070000000400400001")]
    [Arguments("empty data", "01030000000700000000")]
    [Arguments("an unknown type", "010a0000000700000000")]
    [Arguments("invalid UTF-8", "010600000007000000040000c328")]
    [Arguments("a stream opened by the server", "010101020304000000131435000800006d792d686f73742e6c6f63616c")]
    public async Task Decoder_Should_Refuse_What_Upstream_Refuses(string defect, string message) =>
        await Assert.That(Decode(message: Convert.FromHexString(message ?? string.Empty)).Type).IsEqualTo(BrowserTunnelFrameType.Malformed).Because(defect);

    private static BrowserTunnelFrame Decode(byte[] message) =>
        new BrowserTunnelFrameDecoder(ArrayPool<byte>.Shared).Decode(WebSocketMessageType.Binary, message, message.Length);

    private BrowserTunnelFrame Decode(string name) => Decode(Convert.FromHexString(_wire[name]!.GetValue<string>()));

    private async Task AssertBytesAsync(string name, ArraySegment<byte> frame) =>
        await Assert.That(Convert.ToHexString([.. frame])).IsEqualTo(_wire[name]!.GetValue<string>().ToUpperInvariant());
}
