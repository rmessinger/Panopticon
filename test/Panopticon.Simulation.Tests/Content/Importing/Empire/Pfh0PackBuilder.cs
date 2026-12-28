using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Builds PFH0 pack images in memory. Layout: 24-byte header, NUL-terminated dependency names, then per file
/// a u32 size and NUL-terminated path, then payloads back to back with no alignment.
/// </summary>
internal static class Pfh0PackBuilder
{
    internal const int HeaderSize = 24;

    internal readonly record struct PackedFile(byte[] PathBytes, byte[] Payload);

    internal static byte[] Build(uint typeWord, IReadOnlyList<string> references, IReadOnlyList<PackedFile> files)
    {
        return Assemble(
            typeWord,
            (uint)references.Count,
            ReferenceRegion(references.Select(Encoding.UTF8.GetBytes).ToList()),
            (uint)files.Count,
            FileIndexRegion(files),
            Payloads(files));
    }

    internal static PackedFile File(string path, byte[] payload)
    {
        return new PackedFile(Encoding.UTF8.GetBytes(path), payload);
    }

    /// <summary>Writes the header verbatim, so tests can declare counts that disagree with the regions.</summary>
    internal static byte[] Assemble(
        uint typeWord,
        uint referenceCount,
        byte[] referenceRegion,
        uint fileCount,
        byte[] fileIndexRegion,
        byte[] payloads)
    {
        var bytes = new byte[HeaderSize + referenceRegion.Length + fileIndexRegion.Length + payloads.Length];
        Encoding.ASCII.GetBytes("PFH0").CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), typeWord);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), referenceCount);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)referenceRegion.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), fileCount);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), (uint)fileIndexRegion.Length);
        referenceRegion.CopyTo(bytes, HeaderSize);
        fileIndexRegion.CopyTo(bytes, HeaderSize + referenceRegion.Length);
        payloads.CopyTo(bytes, HeaderSize + referenceRegion.Length + fileIndexRegion.Length);
        return bytes;
    }

    internal static byte[] ReferenceRegion(IEnumerable<byte[]> names)
    {
        var region = new List<byte>();
        foreach (var name in names)
        {
            region.AddRange(name);
            region.Add(0);
        }

        return region.ToArray();
    }

    internal static byte[] FileIndexRegion(IEnumerable<PackedFile> files)
    {
        var region = new List<byte>();
        foreach (var file in files)
        {
            AddU32(region, (uint)file.Payload.Length);
            region.AddRange(file.PathBytes);
            region.Add(0);
        }

        return region.ToArray();
    }

    internal static byte[] Payloads(IEnumerable<PackedFile> files)
    {
        return files.SelectMany(file => file.Payload).ToArray();
    }

    internal static byte[] Utf8(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    internal static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "panopticon-pfh0-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void AddU32(List<byte> buffer, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        buffer.AddRange(bytes.ToArray());
    }
}
