using System.IO.Compression;
using System.Text;

namespace Panopticon.IO;

public sealed class WarBuilderArchive
{
    private readonly string _path;
    private readonly List<WarBuilderArchiveEntry> _entries = [];
    public IReadOnlyList<WarBuilderArchiveEntry> Entries => _entries;
    public bool IsSupported { get; private set; } = true;
    public string? Error { get; private set; }

    public WarBuilderArchive(string path)
    {
        _path = path;
        try { ReadIndex(); }
        catch (UnsupportedWarBuilderArchiveException ex) { IsSupported = false; Error = ex.Message; }
    }

    private void ReadIndex()
    {
        using var stream = File.OpenRead(_path);
        var count = ReadUInt32(stream, "header length");
        if (count != 11) throw Bad("header length must be 11");
        if (ReadByte(stream, "header marker") != 1) throw Bad("header marker is unsupported");
        var magic = ReadChars(stream, 11, "header magic");
        if (magic != "WAR-BUILDER")
        {
            if (magic.StartsWith("WAR", StringComparison.OrdinalIgnoreCase))
                throw new UnsupportedWarBuilderArchiveException($"Archive '{_path}': unsupported WAR-BUILDER variant '{magic}'.");
            throw Bad($"invalid magic '{magic}'");
        }

        var countEntries = ReadUInt32(stream, "entry count");
        if (countEntries > stream.Length / 20) throw Bad("entry count exceeds archive bounds");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < countEntries; i++)
        {
            var path = ReadCountedString(stream, $"entry {i} path");
            if (ReadUInt64(stream, $"entry {i} reserved field") != 0) throw Bad($"entry {i} has nonzero reserved field");
            var offset = ReadUInt32(stream, $"entry {i} offset");
            var length = ReadUInt32(stream, $"entry {i} size");
            if (ReadUInt32(stream, $"entry {i} reserved field") != 0) throw Bad($"entry {i} has nonzero reserved field");
            _ = ReadUInt32(stream, $"entry {i} time");
            var extension = ReadCountedString(stream, $"entry {i} extension");
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.StartsWith('\\') ||
                Path.IsPathRooted(path) || path.Contains(':') ||
                path.Replace('\\', '/').Split('/').Any(p => p is "" or "." or ".."))
                throw Bad($"entry {i} has invalid path '{path}'");
            path = path.Replace('\\', '/');
            if (extension.Length > 0 && !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                path += extension.StartsWith('.') ? extension : "." + extension;
            if (!paths.Add(path)) throw Bad($"entry {i} duplicates normalized path '{path}'");
            var entryOffset = stream.Position;
            _ = entryOffset;
            var saved = stream.Position;
            if (offset > stream.Length - 4) throw Bad($"entry {i} payload offset is outside archive");
            stream.Position = offset;
            var compressed = ReadUInt32(stream, $"entry {i} compressed length");
            if ((ulong)offset + 4 + compressed > (ulong)stream.Length) throw Bad($"entry {i} compressed payload is outside archive");
            stream.Position = saved;
            _entries.Add(new WarBuilderArchiveEntry(path, length, offset, compressed, _path));
        }
    }

    public Stream Open(WarBuilderArchiveEntry entry)
    {
        try
        {
            using var input = File.OpenRead(_path);
            input.Position = entry.Offset + 4L;
            using var bounded = new BoundedStream(input, entry.CompressedLength);
            using var zlib = new ZLibStream(bounded, CompressionMode.Decompress);
            using var output = new MemoryStream((int)Math.Min(entry.Length, 1024 * 1024));
            var buffer = new byte[81920];
            while (true)
            {
                var read = zlib.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if ((ulong)output.Length + (uint)read > entry.Length) throw new InvalidDataException("decompressed output exceeds declared size");
                output.Write(buffer, 0, read);
            }

            if (output.Length != entry.Length) throw new InvalidDataException("decompressed output is shorter than declared size");
            return new MemoryStream(output.ToArray(), writable: false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new InvalidDataException($"WAR-BUILDER archive '{_path}', entry '{entry.FullName}': {ex.Message}", ex);
        }
    }

    private InvalidDataException Bad(string message) => new($"WAR-BUILDER archive '{_path}': {message}.");
    private static byte ReadByte(Stream s, string field) { var b = s.ReadByte(); if (b < 0) throw new InvalidDataException($"truncated {field}"); return (byte)b; }
    private static uint ReadUInt32(Stream s, string field) { Span<byte> b = stackalloc byte[4]; ReadExact(s, b, field); return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b); }
    private static ulong ReadUInt64(Stream s, string field) { Span<byte> b = stackalloc byte[8]; ReadExact(s, b, field); return System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(b); }
    private static void ReadExact(Stream s, Span<byte> b, string field) { if (s.Read(b) != b.Length) throw new InvalidDataException($"truncated {field}"); }
    private static string ReadChars(Stream s, int count, string field) { var b = new byte[count * 2]; if (s.Read(b) != b.Length) throw new InvalidDataException($"truncated {field}"); return Encoding.Unicode.GetString(b); }
    private static string ReadCountedString(Stream s, string field) { var n = ReadUInt32(s, field + " length"); if (n > 32768) throw new InvalidDataException($"invalid {field} length"); if (ReadByte(s, field + " marker") != 1) throw new InvalidDataException($"invalid {field} marker"); return ReadChars(s, (int)n, field); }

    private sealed class BoundedStream(Stream source, long remaining) : Stream
    {
        private long _remaining = remaining;
        public override int Read(byte[] buffer, int offset, int count) { var n = source.Read(buffer, offset, (int)Math.Min(count, _remaining)); _remaining -= n; return n; }
        public override int Read(Span<byte> buffer) { var n = source.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]); _remaining -= n; return n; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin so) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

public sealed class UnsupportedWarBuilderArchiveException(string message) : IOException(message);
