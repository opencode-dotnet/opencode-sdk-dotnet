using System.Net.WebSockets;
using OpenCode.Sdk.Machines.Internal.Connection;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Tests.Connection;

/// <summary>What waits for the machine is limited, also against somebody on the way who has no key.</summary>
public sealed class MachineFrameDecoderTests
{
    [Test]
    [Arguments(0)]
    [Arguments(AesGcmKey.TagSize)]
    public async Task Decode_Should_Refuse_What_Is_Too_Short_For_A_Frame(int length)
    {
        var decoder = new MachineFrameDecoder();

        await Assert.That(() => decoder.Decode(WebSocketMessageType.Binary, new byte[length], length)).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Decode_Should_Refuse_Very_Many_Small_Frames_But_Not_When_They_Are_Taken()
    {
        const int size = AesGcmKey.TagSize + 1;
        const int frames = LinkFrame.MaxMessageSize / 1_024;
        var frame = new byte[size];
        var decoder = new MachineFrameDecoder();
        for (var index = 0; index < frames * 2; index++)
        {
            _ = decoder.Decode(WebSocketMessageType.Binary, frame, size);
            decoder.Taken(size);
        }

        for (var index = 0; index < frames; index++)
        {
            _ = decoder.Decode(WebSocketMessageType.Binary, frame, size);
        }

        await Assert.That(() => decoder.Decode(WebSocketMessageType.Binary, frame, size)).Throws<OpenCodeTransportException>();
    }
}
