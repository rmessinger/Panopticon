using System.IO;
using System.IO.Compression;
using System.Text;

namespace Panopticon.Tests.Data.WarBuilder;

internal static class SyntheticWarBuilderBigBuilder
{
    public static string Build(string path, string entryName, byte[] content)
    {
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, true)) z.Write(content);
        var data = compressed.ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.Unicode, true);
        WriteString(writer, "WAR-BUILDER");
        writer.Write(1u);
        var indexStart = output.Position;
        WriteString(writer, entryName);
        writer.Write(0UL);
        var offsetPos = output.Position;
        writer.Write(0u);
        writer.Write((uint)content.Length);
        writer.Write(0u);
        writer.Write(0u);
        WriteString(writer, Path.GetExtension(entryName));
        var payloadOffset = checked((uint)output.Position);
        var endOfIndex = output.Position;
        output.Position = offsetPos;
        writer.Write(payloadOffset);
        output.Position = endOfIndex;
        writer.Write((uint)data.Length);
        writer.Write(data);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, output.ToArray());
        return path;
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write((uint)value.Length);
        writer.Write((byte)1);
        writer.Write(Encoding.Unicode.GetBytes(value));
    }
}
