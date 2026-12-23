using OpenCode.Sdk.Machines.Internal.Link;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Machines.Tests.Link;

public sealed class LinkFrameTests : IDisposable
{
    private readonly LinkSession _server = CreateSession(send: 0x22, receive: 0x33);
    private readonly LinkSession _machine = CreateSession(send: 0x33, receive: 0x22);

    public void Dispose()
    {
        _server.Dispose();
        _machine.Dispose();
    }

    [Test]
    [Arguments(0, 1)]
    [Arguments(LinkFrame.PieceSize, 1)]
    [Arguments(LinkFrame.PieceSize + 1, 2)]
    [Arguments((LinkFrame.PieceSize * 2) + 7, 3)]
    public async Task Read_Should_Return_The_Message_That_Was_Written_In_Pieces(int length, int frames)
    {
        var message = CreateMessage(length);
        var writer = new LinkFrameWriter(_server);
        var reader = new LinkFrameReader(_machine);

        ArraySegment<byte>? read = null;
        for (var index = 0; index < frames; index++)
        {
            await Assert.That(read).IsNull();
            read = reader.Read(writer.Write(message, index * LinkFrame.PieceSize));
        }

        await Assert.That(read).IsNotNull();
        await Assert.That(read!.Value.ToArray()).IsEquivalentTo(message, CollectionOrdering.Matching);
    }

    /// <summary>
    /// OpenCode recorded no message of two frames. The hashes come from Node's AES-GCM and OpenCode's frame layout, not
    /// from this code: a writer and a reader with the same wrong layout would understand each other.
    /// </summary>
    [Test]
    [Arguments(0, 65_535, "8994ABBC8E607AB2F51F0B1DBC4B77148FB2AC90CD97FB702F16703C28ED0597")]
    [Arguments(65_518, 18, "68A1F54DF3FCD63F287A7648B1C630EBE8C40BF1E33B42606A34C450F1020F14")]
    public async Task Write_Should_Cut_A_Message_As_OpenCode_Does(int offset, int size, string hash)
    {
        var message = CreateMessage(65_519);
        var writer = new LinkFrameWriter(_server);
        var frame = writer.Write(message, offset: 0);
        if (offset > 0)
        {
            frame = writer.Write(message, offset);
        }

        await Assert.That(frame.Count).IsEqualTo(size);
        await Assert.That(Convert.ToHexString(LinkHash.Compute([.. frame]))).IsEqualTo(hash);
    }

    [Test]
    [Arguments(2, LinkFrame.MaxPlaintextSize)]
    [Arguments(LinkFrame.More, 100)]
    public async Task Read_Should_Refuse_An_Unknown_Kind_And_A_Short_Piece_That_Goes_On(int kind, int length)
    {
        var frame = CreateFrame(kind, length);
        var reader = new LinkFrameReader(_machine);

        _ = await Assert.That(() => reader.Read(frame)).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Read_Should_Refuse_A_Message_Above_The_Limit()
    {
        var writer = new LinkFrameWriter(_server);
        var reader = new LinkFrameReader(_machine, maxMessageSize: LinkFrame.PieceSize + 1);
        var message = CreateMessage(LinkFrame.PieceSize + 2);
        _ = reader.Read(writer.Write(message, offset: 0));

        _ = await Assert.That(() => reader.Read(writer.Write(message, LinkFrame.PieceSize))).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task Read_Should_Refuse_A_Repeated_Frame()
    {
        var frame = new LinkFrameWriter(_server).Write(CreateMessage(3), offset: 0);
        var reader = new LinkFrameReader(_machine);
        _ = reader.Read(frame);

        _ = await Assert.That(() => reader.Read(frame)).Throws<OpenCodeTransportException>();
    }

    /// <summary>
    /// The frame after the bad one is a good one. Without the end, the reader would join it to the piece before the bad
    /// frame, and the machine would go on sending.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Read_Should_End_Both_Directions_After_A_Bad_Frame(bool authentic)
    {
        var message = CreateMessage(LinkFrame.PieceSize + 1);
        var writer = new LinkFrameWriter(_server);
        var reader = new LinkFrameReader(_machine);
        _ = reader.Read(writer.Write(message, offset: 0));
        var bad = authentic ? CreateFrame(kind: 2, length: 10) : new ArraySegment<byte>(new byte[100]);
        _ = await Assert.That(() => reader.Read(bad)).Throws<OpenCodeTransportException>();
        var good = writer.Write(message, LinkFrame.PieceSize);

        _ = await Assert.That(() => reader.Read(good)).Throws<OpenCodeTransportException>();
        _ = await Assert.That(() => new LinkFrameWriter(_machine).Write(message, offset: 0)).Throws<OpenCodeTransportException>();
    }

    private static LinkSession CreateSession(byte send, byte receive) => new(new LinkKeys(CreateKey(send), CreateKey(receive)));

    private static byte[] CreateKey(byte value) => [.. Enumerable.Repeat(value, AesGcmKey.KeySize)];

    private static ArraySegment<byte> CreateMessage(int length) => new([.. Enumerable.Range(0, length).Select(static value => (byte)(value % 251))]);

    private ArraySegment<byte> CreateFrame(int kind, int length)
    {
        var plaintext = new byte[length];
        plaintext[0] = (byte)kind;
        var frame = new byte[length + AesGcmKey.TagSize];
        _ = _server.Send.Encrypt([], new ArraySegment<byte>(plaintext), frame);
        return new ArraySegment<byte>(frame);
    }
}
