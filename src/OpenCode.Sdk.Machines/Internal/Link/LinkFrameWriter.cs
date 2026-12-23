using System.Diagnostics;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>Cuts messages into encrypted frames. One message is written to its end before the next begins.</summary>
internal sealed class LinkFrameWriter(LinkSession session)
{
    private readonly byte[] _plaintext = new byte[LinkFrame.MaxPlaintextSize];
    private readonly byte[] _frame = new byte[LinkFrame.MaxSize];

    /// <summary>
    /// Writes the frame of the piece that starts at <paramref name="offset"/>. The caller goes on with the next
    /// <see cref="LinkFrame.PieceSize"/> bytes while there are any; an empty message has one frame.
    /// </summary>
    /// <returns>The encrypted frame, valid until the next call.</returns>
    public ArraySegment<byte> Write(ArraySegment<byte> message, int offset)
    {
        Debug.Assert(message.Count <= LinkFrame.MaxMessageSize, "The caller refuses a longer message before its first frame.");
        var length = Math.Min(LinkFrame.PieceSize, message.Count - offset);
        _plaintext[0] = offset + length < message.Count ? LinkFrame.More : LinkFrame.Final;
        message.AsSpan(offset, length).CopyTo(_plaintext.AsSpan(1));
        var written = session.Send.Encrypt([], new ArraySegment<byte>(_plaintext, 0, length + 1), _frame);
        return new ArraySegment<byte>(_frame, 0, written);
    }
}
