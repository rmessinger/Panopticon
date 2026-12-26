using System;
using System.IO;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Read-only stream that reports a length beyond 4 GiB without allocating it. Bytes past the head
/// read as zero, so tests can cover 64-bit offsets over a pack too large to materialize.
/// </summary>
internal sealed class Pfh5SparseStream : Stream
{
    private readonly byte[] _head;
    private long _position;

    public Pfh5SparseStream(byte[] head, long length)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, (long)head.Length);
        _head = head;
        Length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= Length)
        {
            return 0;
        }

        var available = (int)Math.Min(count, Length - _position);
        for (var i = 0; i < available; i++)
        {
            var at = _position + i;
            buffer[offset + i] = at < _head.Length ? _head[at] : (byte)0;
        }

        _position += available;
        return available;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("Seek before the beginning of the stream.");
        }

        _position = target;
        return target;
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}
