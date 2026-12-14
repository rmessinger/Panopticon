using System.IO;

namespace Panopticon.Data.Ani;

public sealed class IconDirEntry
{
    /// <summary>
    /// Nominal width (in pixels). A raw value of 0 means 256 in the ICO/CUR format.
    /// </summary>
    public uint Width { get; private set; }

    /// <summary>
    /// Nominal height (in pixels). A raw value of 0 means 256 in the ICO/CUR format.
    /// </summary>
    public uint Height { get; private set; }

    public byte NumColors { get; private set; }
    public byte Reserved { get; private set; }
    public ushort HotspotX { get; private set; }
    public ushort HotspotY { get; private set; }
    public uint DataSize { get; private set; }

    /// <summary>
    /// Specifies the offset of image data from the beginning of the ICO/CUR file
    /// </summary>
    public uint DataOffset { get; private set; }

    internal static IconDirEntry Parse(BinaryReader reader)
    {
        return new IconDirEntry
        {
            Width = ReadDimension(reader),
            Height = ReadDimension(reader),
            NumColors = reader.ReadByte(),
            Reserved = reader.ReadByte(),
            HotspotX = reader.ReadUInt16(),
            HotspotY = reader.ReadUInt16(),
            DataSize = reader.ReadUInt32(),
            DataOffset = reader.ReadUInt32()
        };
    }

    private static uint ReadDimension(BinaryReader reader)
    {
        var raw = reader.ReadByte();
        return raw == 0 ? 256u : raw;
    }
}
