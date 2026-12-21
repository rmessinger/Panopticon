using System;

namespace Panopticon.Data.Dds;

internal static class Bc7Decoder
{
    public static void DecodeBlock(ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        var reader = new BlockBitReader(block);
        var mode = 0;
        while (mode < 8 && reader.Read(1) == 0)
        {
            mode++;
        }

        if (mode == 8)
        {
            rgba[..64].Clear();
            return;
        }

        var subsets = mode switch { 0 or 2 => 3, 1 or 3 or 7 => 2, _ => 1 };
        var shapeBits = mode switch { 0 => 4, 1 or 2 or 3 or 7 => 6, _ => 0 };
        var shape = shapeBits == 0 ? 0 : reader.Read(shapeBits);
        var rotation = mode is 4 or 5 ? reader.Read(2) : 0;
        var indexMode = mode == 4 ? reader.Read(1) : 0;
        var endpointCount = subsets * 2;
        var colorBits = mode switch { 0 => 4, 1 => 6, 2 => 5, 3 => 7, 4 => 5, 5 or 6 => 7, _ => 5 };
        var alphaBits = mode switch { 4 => 6, 5 => 8, 6 => 7, 7 => 5, _ => 0 };
        var endpoints = new int[endpointCount, 4];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var endpoint = 0; endpoint < endpointCount; endpoint++)
            {
                endpoints[endpoint, channel] = reader.Read(colorBits);
            }
        }

        if (alphaBits != 0)
        {
            for (var endpoint = 0; endpoint < endpointCount; endpoint++)
            {
                endpoints[endpoint, 3] = reader.Read(alphaBits);
            }
        }
        else
        {
            for (var endpoint = 0; endpoint < endpointCount; endpoint++)
            {
                endpoints[endpoint, 3] = 255;
            }
        }

        var pBits = mode switch { 0 => 6, 1 => 2, 3 or 7 => 4, 6 => 2, _ => 0 };
        for (var p = 0; p < pBits; p++)
        {
            var bit = reader.Read(1);
            var endpoint = pBits == 2 && mode == 1 ? p * 2 : p;
            if (mode == 1)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    endpoints[endpoint, channel] = (endpoints[endpoint, channel] << 1) | bit;
                    endpoints[endpoint + 1, channel] = (endpoints[endpoint + 1, channel] << 1) | bit;
                }
            }
            else
            {
                var channels = mode is 6 or 7 ? 4 : 3;
                for (var channel = 0; channel < channels; channel++)
                {
                    endpoints[endpoint, channel] = (endpoints[endpoint, channel] << 1) | bit;
                }
            }
        }

        for (var endpoint = 0; endpoint < endpointCount; endpoint++)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var channelBits = channel == 3 ? alphaBits : colorBits;
                var hasPBit = mode switch
                {
                    0 => channel < 3,
                    1 => channel < 3,
                    3 => channel < 3,
                    6 => true,
                    7 => true,
                    _ => false
                };
                if (hasPBit)
                {
                    channelBits++;
                }

                if (channelBits > 0 && endpoints[endpoint, channel] != 255)
                {
                    var shifted = endpoints[endpoint, channel] << (8 - channelBits);
                    endpoints[endpoint, channel] = shifted | (shifted >> channelBits);
                }
            }
        }

        var colorIndices = new int[16];
        var alphaIndices = mode is 4 or 5 ? new int[16] : null;
        var colorIndexBits = mode switch
        {
            0 or 1 => 3,
            2 or 3 or 5 or 7 => 2,
            4 => 2,
            6 => 4,
            _ => 2
        };
        var alphaIndexBits = mode switch { 4 => 3, 5 => 2, _ => 0 };
        Span<int> pixelChannels = stackalloc int[4];
        for (var pixel = 0; pixel < 16; pixel++)
        {
            var subset = subsets == 1 ? 0 : Bc7Tables.Partition(subsets, shape, pixel);
            var bits = colorIndexBits;
            if ((subsets > 1 && pixel == Bc7Tables.FixUp(subsets, shape, subset)) || (subsets == 1 && pixel == 0))
            {
                bits--;
            }

            colorIndices[pixel] = reader.Read(bits);
        }

        if (alphaIndices != null)
        {
            for (var pixel = 0; pixel < 16; pixel++)
            {
                alphaIndices[pixel] = reader.Read(alphaIndexBits - (pixel == 0 ? 1 : 0));
            }
        }

        for (var pixel = 0; pixel < 16; pixel++)
        {
            var subset = subsets == 1 ? 0 : Bc7Tables.Partition(subsets, shape, pixel);
            var a = subset * 2;
            var colorWeightBits = colorIndexBits;
            var alphaWeightBits = colorIndexBits;
            var colorIndex = colorIndices[pixel];
            var alphaIndex = colorIndex;
            if (mode == 4)
            {
                colorWeightBits = indexMode == 0 ? 2 : 3;
                alphaWeightBits = indexMode == 0 ? 3 : 2;
                colorIndex = indexMode == 0 ? colorIndices[pixel] : alphaIndices![pixel];
                alphaIndex = indexMode == 0 ? alphaIndices![pixel] : colorIndices[pixel];
            }
            else if (mode == 5)
            {
                alphaIndex = alphaIndices![pixel];
                alphaWeightBits = 2;
            }

            for (var channel = 0; channel < 4; channel++)
            {
                var index = channel == 3 && mode is 4 or 5 ? alphaIndex : colorIndex;
                var weightBits = channel == 3 && mode is 4 or 5 ? alphaWeightBits : colorWeightBits;
                var weights = weightBits == 2 ? Bc7Tables.Weights2 : weightBits == 3 ? Bc7Tables.Weights3 : Bc7Tables.Weights4;
                pixelChannels[channel] = (endpoints[a, channel] * (64 - weights[index])
                    + endpoints[a + 1, channel] * weights[index] + 32) >> 6;
            }

            if (mode is 4 or 5 && rotation != 0)
            {
                (pixelChannels[rotation - 1], pixelChannels[3]) = (pixelChannels[3], pixelChannels[rotation - 1]);
            }

            for (var channel = 0; channel < 4; channel++)
            {
                rgba[pixel * 4 + channel] = (byte)pixelChannels[channel];
            }
        }
    }

    private ref struct BlockBitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _position;

        public BlockBitReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _position = 0;
        }

        public int Read(int count)
        {
            var value = 0;
            for (var bit = 0; bit < count; bit++)
            {
                value |= ((_data[_position >> 3] >> (_position & 7)) & 1) << bit;
                _position++;
            }

            return value;
        }
    }
}
