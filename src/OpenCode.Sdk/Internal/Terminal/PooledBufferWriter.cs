using System.Buffers;

namespace OpenCode.Sdk.Internal;

/// <summary>Collects written bytes in one array rented from a pool; the taker owns that array.</summary>
internal sealed class PooledBufferWriter(ArrayPool<byte> pool, int initialBytes) : IBufferWriter<byte>
{
    private byte[] _buffer = pool.Rent(initialBytes);
    private int _length;

    public ArraySegment<byte> Take()
    {
        var taken = new ArraySegment<byte>(_buffer, 0, _length);
        _buffer = [];
        return taken;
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

        var grown = pool.Rent(Math.Max(needed, _buffer.Length * 2));
        _buffer.AsSpan(0, _length).CopyTo(grown);
        pool.Return(_buffer, clearArray: true);
        _buffer = grown;
    }
}
