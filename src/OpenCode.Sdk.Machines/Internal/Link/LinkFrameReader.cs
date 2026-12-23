using System.Security.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>Decrypts frames and joins the pieces of a message. A frame it refuses ends the link in both directions.</summary>
internal sealed class LinkFrameReader(LinkSession session, int maxMessageSize = LinkFrame.MaxMessageSize)
{
    private readonly byte[] _plaintext = new byte[LinkFrame.MaxPlaintextSize];
    private byte[] _message = [];
    private int _length;

    /// <summary>Reads the next frame.</summary>
    /// <returns>The message this frame completes, valid until the next call, or <see langword="null"/> when it goes on.</returns>
    /// <exception cref="OpenCodeTransportException">The frame is not authentic, malformed, or makes the message too long.</exception>
    public ArraySegment<byte>? Read(ArraySegment<byte> frame)
    {
        try
        {
            return ReadFrame(frame);
        }
        catch
        {
            session.End();
            throw;
        }
    }

    private ArraySegment<byte>? ReadFrame(ArraySegment<byte> frame)
    {
        // An empty plaintext has no first byte, so the shortest frame is one byte longer than its tag.
        if (frame.Count is <= AesGcmKey.TagSize or > LinkFrame.MaxSize)
        {
            throw Malformed();
        }

        var length = Decrypt(frame);
        var kind = _plaintext[0];
        if (kind is not LinkFrame.Final && (kind is not LinkFrame.More || length is not LinkFrame.MaxPlaintextSize))
        {
            throw Malformed();
        }

        var piece = new ArraySegment<byte>(_plaintext, 1, length - 1);
        if (kind is LinkFrame.Final && _length is 0)
        {
            return piece;
        }

        Append(piece);
        if (kind is LinkFrame.More)
        {
            return null;
        }

        var message = new ArraySegment<byte>(_message, 0, _length);
        _message = [];
        _length = 0;
        return message;
    }

    private void Append(ArraySegment<byte> piece)
    {
        var length = _length + piece.Count;
        if (length > maxMessageSize)
        {
            throw new OpenCodeTransportException("The opencode server sent a machine message that is too long.");
        }

        if (length > _message.Length)
        {
            Array.Resize(ref _message, Math.Max(length, _message.Length * 2));
        }

        piece.AsSpan().CopyTo(_message.AsSpan(_length));
        _length = length;
    }

    private int Decrypt(ArraySegment<byte> frame)
    {
        try
        {
            return session.Receive.Decrypt([], frame, _plaintext);
        }
        catch (CryptographicException exception)
        {
            throw new OpenCodeTransportException("The opencode machine link received a frame that is not authentic.", exception);
        }
    }

    private static OpenCodeTransportException Malformed() => new("The opencode server sent a machine frame that is not valid.");
}
