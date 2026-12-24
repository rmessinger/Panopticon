using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Panopticon.IO;

public sealed class WarBuilderArchive
{
    private const uint MaximumStringCharacters = 32768;
    private const uint MaximumEntryCount = 250_000;
    private const long MaximumIndexStringBytes = 128 * 1024 * 1024;
    private readonly string _path;
    private readonly List<WarBuilderArchiveEntry> _entries = [];
    private long _indexStringBytes;

    public IReadOnlyList<WarBuilderArchiveEntry> Entries => _entries;
    public WarBuilderArchiveResult Result { get; private set; }

    public WarBuilderArchive(string path)
    {
        _path = path;
        Result = new(path, WarBuilderArchiveStatus.Failed, "Archive has not been read.");
        try
        {
            ReadIndex();
            Result = new(path, WarBuilderArchiveStatus.Readable, "Archive index is valid.");
        }
        catch (UnsupportedArchiveException exception)
        {
            Result = new(path, WarBuilderArchiveStatus.Unsupported, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            Result = new(path, WarBuilderArchiveStatus.Failed, AddArchiveContext(exception.Message));
        }
    }

    private void ReadIndex()
    {
        using var stream = File.OpenRead(_path);
        var headerLength = ReadUInt32(stream, "header length");
        if (headerLength != 11)
        {
            throw Bad("header length must be 11");
        }

        var marker = ReadByte(stream, "header marker");
        if (marker != 1)
        {
            if (marker > 1)
            {
                throw new UnsupportedArchiveException(
                    $"Archive '{_path}': unsupported WAR-BUILDER header marker {marker}.");
            }

            throw Bad($"header marker must be 1, found {marker}");
        }

        var magic = ReadChars(stream, 11, "header magic");
        if (magic != "WAR-BUILDER")
        {
            if (magic.StartsWith("WAR", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnsupportedArchiveException(
                    $"Archive '{_path}': unsupported WAR-BUILDER variant '{magic}'.");
            }

            throw Bad($"invalid magic '{magic}'");
        }

        var count = ReadUInt32(stream, "entry count");
        if (count > MaximumEntryCount || count > stream.Length / 24)
        {
            throw Bad("entry count exceeds supported archive bounds");
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint index = 0; index < count; index++)
        {
            ReadEntry(stream, index, paths);
        }

        var indexEnd = stream.Position;
        if (_entries.Any(entry => entry.Offset < indexEnd))
        {
            var invalidEntry = _entries.First(entry => entry.Offset < indexEnd);
            throw Bad($"entry '{invalidEntry.FullName}' payload overlaps the archive index");
        }
    }

    private void ReadEntry(Stream stream, uint index, HashSet<string> paths)
    {
        var path = ReadCountedString(stream, $"entry {index} path");
        if (ReadUInt64(stream, $"entry {index} reserved field") != 0)
        {
            throw Bad($"entry {index} has nonzero first reserved field");
        }

        var offset = ReadUInt32(stream, $"entry {index} payload offset");
        var length = ReadUInt32(stream, $"entry {index} uncompressed size");
        if (ReadUInt32(stream, $"entry {index} reserved field") != 0)
        {
            throw Bad($"entry {index} has nonzero second reserved field");
        }

        _ = ReadUInt32(stream, $"entry {index} time");
        var extension = ReadCountedString(stream, $"entry {index} extension");
        path = NormalizeEntryPath(path, extension, index);
        if (!paths.Add(path))
        {
            throw Bad($"entry {index} duplicates normalized path '{path}'");
        }

        if (offset > stream.Length - sizeof(uint))
        {
            throw Bad($"entry {index} payload offset is outside the archive");
        }

        var savedPosition = stream.Position;
        stream.Position = offset;
        var compressedLength = ReadUInt32(stream, $"entry {index} compressed length");
        if ((ulong)offset + sizeof(uint) + compressedLength > (ulong)stream.Length)
        {
            throw Bad($"entry {index} compressed payload is outside the archive");
        }

        stream.Position = savedPosition;
        _entries.Add(new WarBuilderArchiveEntry(path, length, offset, compressedLength, _path));
    }

    private string NormalizeEntryPath(string path, string extension, uint index)
    {
        path = path.Replace('\\', '/');
        ValidateEntryPath(path, index);
        if (extension.Length == 0)
        {
            return path;
        }

        if (string.IsNullOrWhiteSpace(extension) ||
            !string.Equals(extension, extension.Trim(), StringComparison.Ordinal) ||
            extension.Contains('/') ||
            extension.Contains('\\') ||
            extension.Contains(':') ||
            Path.IsPathRooted(extension) ||
            extension is "." or ".." ||
            (extension.StartsWith("..", StringComparison.Ordinal)))
        {
            throw Bad($"entry {index} ('{path}') has invalid extension '{extension}'");
        }

        var normalizedExtension = extension.StartsWith(".", StringComparison.Ordinal)
            ? extension[1..]
            : extension;
        if (normalizedExtension.Length == 0 || normalizedExtension.StartsWith(".", StringComparison.Ordinal))
        {
            throw Bad($"entry {index} ('{path}') has invalid extension '{extension}'");
        }

        var existingExtension = Path.GetExtension(path).TrimStart('.');
        if (!existingExtension.Equals(normalizedExtension, StringComparison.OrdinalIgnoreCase))
        {
            path += "." + normalizedExtension;
        }

        ValidateEntryPath(path, index);
        return path;
    }

    private void ValidateEntryPath(string path, uint index)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            path.StartsWith('/') ||
            path.StartsWith('\\') ||
            Path.IsPathRooted(path) ||
            path.Contains(':') ||
            path.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw Bad($"entry {index} ('{path}') has invalid path");
        }
    }

    public Stream Open(WarBuilderArchiveEntry entry)
    {
        if (!string.Equals(entry.ArchivePath, _path, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"WAR-BUILDER archive '{_path}', entry '{entry.FullName}': entry belongs to a different archive.");
        }

        try
        {
            var input = File.OpenRead(_path);
            input.Position = entry.Offset + sizeof(uint);
            if (entry.CompressedLength < 6)
            {
                input.Dispose();
                throw new InvalidDataException("compressed zlib payload is too short");
            }

            var bounded = new BoundedReadStream(input, entry.CompressedLength);
            var decompressor = new ZLibStream(bounded, CompressionMode.Decompress);
            return new ValidatingEntryStream(decompressor, bounded, input, entry, AddArchiveContext);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            throw EntryError(entry, exception);
        }
    }

    private InvalidDataException EntryError(WarBuilderArchiveEntry entry, Exception exception)
    {
        if (exception is InvalidDataException && exception.Message.Contains($"archive '{_path}', entry '{entry.FullName}'", StringComparison.Ordinal))
        {
            return (InvalidDataException)exception;
        }

        return new InvalidDataException(
            $"WAR-BUILDER archive '{_path}', entry '{entry.FullName}': {exception.Message}",
            exception);
    }

    private string AddArchiveContext(string message)
    {
        var prefix = $"WAR-BUILDER archive '{_path}':";
        return message.StartsWith(prefix, StringComparison.Ordinal)
            ? message
            : $"{prefix} {message}";
    }

    private InvalidDataException Bad(string message) => new(AddArchiveContext(message));

    private sealed class UnsupportedArchiveException(string message) : IOException(message);

    private static byte ReadByte(Stream stream, string field)
    {
        var value = stream.ReadByte();
        if (value < 0)
        {
            throw new InvalidDataException($"truncated {field}");
        }

        return (byte)value;
    }

    private static uint ReadUInt32(Stream stream, string field)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        ReadFully(stream, bytes, field);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    private static ulong ReadUInt64(Stream stream, string field)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        ReadFully(stream, bytes, field);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    private string ReadCountedString(Stream stream, string field)
    {
        var count = ReadUInt32(stream, $"{field} character count");
        if (count > MaximumStringCharacters)
        {
            throw new InvalidDataException($"invalid {field} character count {count}");
        }

        if (ReadByte(stream, $"{field} marker") != 1)
        {
            throw new InvalidDataException($"invalid {field} marker");
        }

        var byteCount = checked((int)((ulong)count * sizeof(char)));
        if (byteCount > stream.Length - stream.Position)
        {
            throw new InvalidDataException($"truncated {field}");
        }

        _indexStringBytes += byteCount;
        if (_indexStringBytes > MaximumIndexStringBytes)
        {
            throw new InvalidDataException("archive index strings exceed the supported allocation limit");
        }

        var bytes = new byte[byteCount];
        ReadFully(stream, bytes, field);
        return Encoding.Unicode.GetString(bytes);
    }

    private static string ReadChars(Stream stream, int count, string field)
    {
        var byteCount = checked(count * sizeof(char));
        var bytes = new byte[byteCount];
        ReadFully(stream, bytes, field);
        return Encoding.Unicode.GetString(bytes);
    }

    private static void ReadFully(Stream stream, Span<byte> bytes, string field)
    {
        try
        {
            stream.ReadExactly(bytes);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException($"truncated {field}", exception);
        }
    }

    private sealed class BoundedReadStream(Stream source, long remaining) : Stream
    {
        private readonly long _length = remaining;
        private long _remaining = remaining;
        private readonly byte[] _tail = new byte[sizeof(uint)];
        private long _tailCount;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = source.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            Track(buffer.AsSpan(offset, read));
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = source.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= read;
            Track(buffer[..read]);
            return read;
        }

        private void Track(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                _tail[(int)(_tailCount % _tail.Length)] = value;
                _tailCount++;
            }
        }

        public uint GetChecksum()
        {
            if (_remaining != 0 || _tailCount != _length)
            {
                throw new InvalidDataException("compressed zlib input was truncated");
            }

            if (_tailCount < _tail.Length)
            {
                throw new InvalidDataException("compressed zlib input has no checksum");
            }

            var index = (int)(_tailCount % _tail.Length);
            var expected = (uint)(_tail[index] << 24 |
                                  _tail[(index + 1) % 4] << 16 |
                                  _tail[(index + 2) % 4] << 8 |
                                  _tail[(index + 3) % 4]);
            return expected;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ValidatingEntryStream(
        Stream decompressor,
        Stream bounded,
        Stream input,
        WarBuilderArchiveEntry entry,
        Func<string, string> context) : Stream
    {
        private uint _read;
        private uint _adlerA = 1;
        private uint _adlerB;
        private bool _verified;
        private bool _disposed;

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                if (buffer.IsEmpty)
                {
                    return 0;
                }

                if (_verified)
                {
                    return 0;
                }

                if (_read == entry.Length)
                {
                    Span<byte> extra = stackalloc byte[1];
                    if (decompressor.Read(extra) != 0)
                    {
                        throw new InvalidDataException("decompressed output exceeds declared size");
                    }

                    var expectedChecksum = ((BoundedReadStream)bounded).GetChecksum();
                    var actualChecksum = (_adlerB << 16) | _adlerA;
                    if (expectedChecksum != actualChecksum)
                    {
                        throw new InvalidDataException("zlib checksum is missing or invalid");
                    }

                    _verified = true;
                    return 0;
                }

                var allowed = (int)Math.Min(buffer.Length, entry.Length - _read);
                var read = decompressor.Read(buffer[..allowed]);
                if (read == 0)
                {
                    throw new InvalidDataException("decompressed output is shorter than declared size");
                }

                _read += (uint)read;
                foreach (var value in buffer[..read])
                {
                    _adlerA = (_adlerA + value) % 65521;
                    _adlerB = (_adlerB + _adlerA) % 65521;
                }

                return read;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                throw new InvalidDataException(
                    $"{context($"entry '{entry.FullName}': {exception.Message}")}",
                    exception);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                decompressor.Dispose();
                bounded.Dispose();
                input.Dispose();
                _disposed = true;
            }

            base.Dispose(disposing);
        }

        public override bool CanRead => !_disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => entry.Length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
