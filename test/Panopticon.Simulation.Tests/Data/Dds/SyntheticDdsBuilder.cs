using System;
using System.IO;
using System.Text;

namespace Panopticon.Tests.Data.Dds;

internal static class SyntheticDdsBuilder
{
    public static byte[] Build(
        int width,
        int height,
        uint fourCc,
        byte[] payload,
        uint mipCount = 1,
        uint? dxgiFormat = null,
        uint resourceDimension = 3,
        uint arraySize = 1,
        uint miscFlags2 = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("DDS "));
        writer.Write(124u);
        writer.Write(mipCount > 1 ? 0xa1007u : 0x1007u);
        writer.Write((uint)height);
        writer.Write((uint)width);
        writer.Write((uint)payload.Length);
        writer.Write(0u);
        writer.Write(mipCount);
        for (var i = 0; i < 11; i++) writer.Write(0u);
        writer.Write(32u);
        writer.Write(4u);
        writer.Write(fourCc);
        writer.Write(0u);
        for (var i = 0; i < 4; i++) writer.Write(0u);
        writer.Write(mipCount > 1 ? 0x401008u : 0x1000u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        if (dxgiFormat.HasValue)
        {
            writer.Write(dxgiFormat.Value);
            writer.Write(resourceDimension);
            writer.Write(0u);
            writer.Write(arraySize);
            writer.Write(miscFlags2);
        }

        writer.Write(payload);
        return stream.ToArray();
    }

    public static byte[] BuildPayload(int width, int height, int blockSize, byte fill = 0)
    {
        var blocksWide = (width + 3) / 4;
        var blocksHigh = (height + 3) / 4;
        var payload = new byte[blocksWide * blocksHigh * blockSize];
        if (fill != 0)
        {
            Array.Fill(payload, fill);
        }

        return payload;
    }
}
