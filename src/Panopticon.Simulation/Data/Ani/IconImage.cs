using System;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Panopticon.Data.Ani;

public sealed class IconImage
{
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>
    /// Pixels decoded from a PNG sub-image, in [R, G, B, A] byte order. Null for DIB sub-images.
    /// </summary>
    private byte[] _decodedPixels;

    public BmpInfoHeader Header { get; private set; }
    public BmpColorTable ColorTable { get; private set; }
    public BmpRasterData XorMask { get; private set; }
    public BmpRasterData AndMask { get; private set; }

    /// <summary>
    /// Pixel width of the decoded image. For DIB sub-images this is the header width.
    /// </summary>
    public int Width { get; private set; }

    /// <summary>
    /// Pixel height of the decoded image. For DIB sub-images this is half of the header height, which includes the AND mask.
    /// </summary>
    public int Height { get; private set; }

    public bool IsPng { get; private set; }

    internal static IconImage Parse(BinaryReader reader)
    {
        var startPosition = reader.BaseStream.Position;

        var signature = reader.ReadBytes(PngSignature.Length);
        if (PngSignature.AsSpan().SequenceEqual(signature))
        {
            // The PNG sub-image spans the rest of the entry, so consume it all.
            reader.BaseStream.Position = startPosition;
            var pngBytes = reader.ReadBytes((int)(reader.BaseStream.Length - startPosition));

            using var image = Image.Load<Rgba32>(pngBytes);

            var decodedPixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(decodedPixels);

            return new IconImage
            {
                Width = image.Width,
                Height = image.Height,
                IsPng = true,
                _decodedPixels = decodedPixels
            };
        }

        reader.BaseStream.Position = startPosition;

        var infoHeader = BmpInfoHeader.Parse(reader);

        if (infoHeader.Compression != 0)
        {
            throw new NotSupportedException();
        }

        int numColorTableEntries;
        switch (infoHeader.BitCount)
        {
            case 4:
            case 8:
                numColorTableEntries = (int)MathF.Pow(2, infoHeader.BitCount);
                break;

            case 24:
            case 32:
                numColorTableEntries = (int)infoHeader.ColorsUsed;
                break;

            default:
                throw new NotSupportedException();
        }

        var colorTable = BmpColorTable.Parse(reader, numColorTableEntries);

        var xorMask = BmpRasterData.Parse(reader, infoHeader.Width, infoHeader.Height / 2, infoHeader.BitCount);
        var andMask = BmpRasterData.Parse(reader, infoHeader.Width, infoHeader.Height / 2, 1);

        return new IconImage
        {
            Header = infoHeader,
            ColorTable = colorTable,
            XorMask = xorMask,
            AndMask = andMask,
            Width = infoHeader.Width,
            Height = infoHeader.Height / 2
        };
    }

    public byte[] GetBgraPixels()
    {
        if (IsPng)
        {
            return (byte[])_decodedPixels.Clone();
        }

        var width = Header.Width;
        var height = Header.Height / 2;

        var pixels = new byte[width * height * 4];

        var dstIndex = 0;
        var andMaskIndex = 0;
        var xorMaskIndex = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var alpha = 255;

                byte red, green, blue;

                switch (Header.BitCount)
                {
                    case 4:
                    case 8:
                        var color = ColorTable.Entries[XorMask.Pixels[xorMaskIndex++]];
                        blue = color.Blue;
                        green = color.Green;
                        red = color.Red;
                        break;

                    case 24:
                        red = XorMask.Pixels[xorMaskIndex++];
                        green = XorMask.Pixels[xorMaskIndex++];
                        blue = XorMask.Pixels[xorMaskIndex++];
                        break;

                    case 32:
                        red = XorMask.Pixels[xorMaskIndex++];
                        green = XorMask.Pixels[xorMaskIndex++];
                        blue = XorMask.Pixels[xorMaskIndex++];
                        alpha = XorMask.Pixels[xorMaskIndex++];
                        break;

                    default:
                        throw new InvalidOperationException();
                }

                pixels[dstIndex++] = blue;
                pixels[dstIndex++] = green;
                pixels[dstIndex++] = red;

                var isTransparent = AndMask.Pixels[andMaskIndex++] == 1;

                pixels[dstIndex++] = isTransparent ? (byte)0 : (byte)alpha;
            }
        }

        return pixels;
    }
}
