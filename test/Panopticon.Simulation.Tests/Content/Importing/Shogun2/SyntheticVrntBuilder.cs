using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>One synthetic category. A category with no choices is written as an empty record.</summary>
internal sealed record SyntheticVrntCategory(string Name, IReadOnlyList<SyntheticVrntChoice> Choices);

/// <summary>One synthetic choice: mesh path and texture stem, as stored.</summary>
internal sealed record SyntheticVrntChoice(string MeshPath, string TextureStem);

/// <summary>
/// Builds VRNT bytes for versions 0 and 2 with the measured layout (see <c>VrntFile</c>): header, category
/// table of 528-byte records, then a mesh table of 1026-byte records. Fixed strings are UTF-16LE, NUL padded.
/// </summary>
internal static class SyntheticVrntBuilder
{
    public const int Version0HeaderSize = 20;
    public const int Version2HeaderSize = 24;
    public const int CategoryRecordSize = 528;
    public const int MeshRecordSize = 1026;

    private const int FixedStringBytes = 512;

    public static byte[] Build(uint version, IReadOnlyList<SyntheticVrntCategory> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        if (version != 0 && version != 2)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Only versions 0 and 2 are synthesised.");
        }

        var headerSize = version == 2 ? Version2HeaderSize : Version0HeaderSize;
        var meshOffset = headerSize + categories.Count * CategoryRecordSize;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("VRNT"));
        writer.Write(version);
        writer.Write((uint)categories.Count);
        writer.Write((uint)headerSize);
        writer.Write((uint)meshOffset);
        if (version == 2)
        {
            writer.Write(1u);
        }

        var first = 0;
        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            WriteFixedString(writer, category.Name);
            writer.Write((uint)i);
            writer.Write(0u);
            writer.Write((uint)category.Choices.Count);
            writer.Write((uint)first);
            first += category.Choices.Count;
        }

        foreach (var category in categories)
        {
            foreach (var choice in category.Choices)
            {
                WriteFixedString(writer, choice.MeshPath);
                WriteFixedString(writer, choice.TextureStem);
                writer.Write((ushort)0);
            }
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteFixedString(BinaryWriter writer, string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text);
        if (bytes.Length >= FixedStringBytes)
        {
            throw new ArgumentException($"'{text}' does not fit a {FixedStringBytes}-byte field with its terminator.", nameof(text));
        }

        var field = new byte[FixedStringBytes];
        bytes.CopyTo(field, 0);
        writer.Write(field);
    }
}
