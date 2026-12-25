using System.Buffers;

namespace OpenCode.Sdk.Internal;

/// <summary>Collects written bytes in one array rented from a pool. One use runs from <see cref="Begin"/> to <see cref="Take"/> or <see cref="Abandon"/>.</summary>
/// <remarks>What was written is cleared before an array goes back to the pool, since it can hold credentials and typed text.</remarks>
internal sealed class PooledBufferWriter : IBufferWriter<byte>
{
    private ArrayPool<byte> _pool = ArrayPool<byte>.Shared;
    private byte[] _buffer = [];
    private int _length;

    /// <summary>Gets what was written since <see cref="Begin"/>, valid until the array goes back.</summary>
    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    public void Begin(ArrayPool<byte> pool, int initialBytes)
    {
        _pool = pool;
        _buffer = pool.Rent(initialBytes);
        _length = 0;
    }

    /// <summary>Hands over the written bytes at offset zero of the rented array, which the caller owns from here on.</summary>
    public ArraySegment<byte> Take()
    {
        var written = new ArraySegment<byte>(_buffer, 0, _length);
        _buffer = [];
        return written;
    }

    public void Abandon()
    {
        // The writer may have written past the committed length, so the whole array is cleared.
        _buffer.AsSpan().Clear();
        _pool.Return(_buffer);
        _buffer = [];
    }

    public void Advance(int count) => _length += count;

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Reserve(sizeHint);
        return _buffer.AsMemory(_length);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Reserve(sizeHint);
        return _buffer.AsSpan(_length);
    }

    private void Reserve(int sizeHint)
    {
        var needed = _length + Math.Max(sizeHint, 1);
        if (needed <= _buffer.Length)
        {
            return;
        }

        var grown = _pool.Rent(Math.Max(needed, _buffer.Length * 2));
        _buffer.AsSpan(0, _length).CopyTo(grown);
        _buffer.AsSpan(0, _length).Clear();
        _pool.Return(_buffer);
        _buffer = grown;
    }
}
