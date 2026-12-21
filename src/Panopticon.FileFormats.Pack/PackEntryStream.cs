using System;
using System.IO;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// A bounded, read-only view of stored (raw) pack bytes. The pack's shared stream is not safe for
/// concurrent use, so each read repositions it under the pack lock, mirroring BarEntryStream.
/// </summary>
internal sealed class PackEntryStream : Stream
{
    private readonly PackFile _pack;
    private readonly long _offset;
    private readonly long _length;
    private long _position;

    public PackEntryStream(PackFile pack, ulong offset, uint length)
    {
        _pack = pack;
        _offset = (long)offset;
        _length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set
        {
            if (value < 0)
            {
                throw new IOException("An attempt was made to move the position before the beginning of the stream.");
            }

            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (buffer.Length - offset < count)
        {
            throw new ArgumentException("Offset and count exceed the buffer length.");
        }

        var remaining = _length - _position;
        if (remaining <= 0 || count == 0)
        {
            return 0;
        }

        var toRead = (int)Math.Min(count, remaining);
        int read;
        lock (_pack.LockObject)
        {
            _pack.Stream.Seek(_offset + _position, SeekOrigin.Begin);
            read = _pack.Stream.Read(buffer, offset, toRead);
        }

        if (read == 0)
        {
            throw new EndOfStreamException($"Pack '{_pack.Path}' ended inside a stored entry range.");
        }

        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, null),
        };

        if (target < 0)
        {
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");
        }

        _position = target;
        return _position;
    }

    public override void Flush()
    {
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
