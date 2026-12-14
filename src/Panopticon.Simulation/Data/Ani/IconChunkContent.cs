using System;
using System.IO;
using System.Text;
using Panopticon.FileFormats;

namespace Panopticon.Data.Ani;

public sealed class IconChunkContent : RiffChunkContent
{
    public IconType IconType { get; private set; }
    public ushort NumImages { get; private set; }
    public IconDirEntry[] IconDirEntries { get; private set; }
    public IconImage[] Images { get; private set; }

    internal static IconChunkContent Parse(BinaryReader reader, long endPosition)
    {
        var startPosition = reader.BaseStream.Position;

        // Should be 0, but isn't always.
        var _ = reader.ReadUInt16();

        var type = reader.ReadUInt16AsEnum<IconType>();

        var numImages = reader.ReadUInt16();
        if (numImages == 0)
        {
            throw new InvalidDataException();
        }

        var iconDirEntries = new IconDirEntry[numImages];
        for (var i = 0; i < numImages; i++)
        {
            iconDirEntries[i] = IconDirEntry.Parse(reader);
        }

        var currentPosition = reader.BaseStream.Position;
        var startingOffset = currentPosition - startPosition;

        var rasterDataBytes = reader.ReadBytes((int)(endPosition - currentPosition));

        var images = new IconImage[numImages];

        for (var i = 0; i < numImages; i++)
        {
            using (var rasterDataStream = new MemoryStream(rasterDataBytes, (int)(iconDirEntries[i].DataOffset - startingOffset), (int)iconDirEntries[i].DataSize))
            using (var rasterDataReader = new BinaryReader(rasterDataStream, Encoding.ASCII, true))
            {
                images[i] = IconImage.Parse(rasterDataReader);

                if (rasterDataStream.Position != rasterDataStream.Length)
                {
                    throw new InvalidDataException();
                }
            }
        }

        return new IconChunkContent
        {
            IconType = type,
            NumImages = numImages,
            IconDirEntries = iconDirEntries,
            Images = images
        };
    }

    public CursorImage GetImage(int index)
    {
        var iconDirEntry = IconDirEntries[index];
        var image = Images[index];

        var pixels = image.GetBgraPixels();

        return new CursorImage(
            (uint)image.Width,
            (uint)image.Height,
            iconDirEntry.HotspotX,
            iconDirEntry.HotspotY,
            pixels);
    }

    /// <summary>
    /// Selects the entry whose nominal size is exactly <paramref name="targetSize"/>, else the smallest entry larger than it, else the largest entry.
    /// </summary>
    public CursorImage GetBestImage(int targetSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetSize);

        var smallestLargerIndex = -1;
        var smallestLargerSize = int.MaxValue;
        var largestIndex = 0;
        var largestSize = -1;

        for (var i = 0; i < IconDirEntries.Length; i++)
        {
            var entrySize = (int)Math.Max(IconDirEntries[i].Width, IconDirEntries[i].Height);

            if (entrySize == targetSize)
            {
                return GetImage(i);
            }

            if (entrySize > targetSize && entrySize < smallestLargerSize)
            {
                smallestLargerIndex = i;
                smallestLargerSize = entrySize;
            }

            if (entrySize > largestSize)
            {
                largestIndex = i;
                largestSize = entrySize;
            }
        }

        return GetImage(smallestLargerIndex >= 0 ? smallestLargerIndex : largestIndex);
    }
}

public enum IconType : ushort
{
    Ico = 1,
    Cur = 2
}
