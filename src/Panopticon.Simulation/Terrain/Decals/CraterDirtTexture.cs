using System;
using System.Numerics;
using Panopticon.Utilities;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Terrain.Decals;

// Four crater variants in a 2x2 grid of cells, each one third of the texture (see TerrainDecalMesher UV rule).
// Normalised radius r is 2 * distance from the cell centre, so r = 1 at the cell edge midpoint.
internal static class CraterDirtTexture
{
    internal const int Size = 384;

    // Stop at 48 px (16 px cells) so coarse mips never blend neighbouring variants into a visible square.
    private const int MipCount = 4;
    private const float OuterRadius = 0.85f;
    private const float InteriorRadius = 0.65f;
    private const float RimStart = 0.5f;
    private const float FreshAlpha = 0.9f;
    private static readonly Vector3 FreshColour = new(70, 55, 40);
    private static readonly Vector3 RimColour = new(120, 100, 75);

    internal static Texture Create(GraphicsDevice graphicsDevice)
    {
        var mips = new TextureMipMapData[MipCount];
        var data = BuildPixels(Size);
        var size = Size;
        for (var level = 0; level < MipCount; level++)
        {
            mips[level] = new TextureMipMapData(data, (uint)(size * 4), (uint)(size * size * 4), (uint)size, (uint)size);
            if (level + 1 < MipCount)
            {
                data = Downsample(data, size, size / 2);
                size /= 2;
            }
        }

        var texture = graphicsDevice.CreateStaticTexture2D((uint)Size, (uint)Size, 1, mips, PixelFormat.R8_G8_B8_A8_UNorm, false);
        texture.Name = "CraterDirt";
        return texture;
    }

    // Straight (non-premultiplied) RGBA8. Colour is written at every pixel, not only where alpha is nonzero,
    // so box-filtered mips do not darken the mark edges.
    internal static byte[] BuildPixels(int size)
    {
        if (size < 3 || size % 3 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Size must be a multiple of 3.");
        }

        var cell = size / 3;
        var pixels = new byte[size * size * 4];
        for (var cy = 0; cy < 2; cy++)
        {
            for (var cx = 0; cx < 2; cx++)
            {
                FillCell(pixels, size, cell, cx, cy, variant: cy * 2 + cx);
            }
        }

        return pixels;
    }

    private static void FillCell(byte[] pixels, int size, int cell, int cx, int cy, int variant)
    {
        var seed = (uint)(variant + 1) * 0x9E3779B9u;
        for (var local = 0; local < cell; local++)
        {
            for (var localX = 0; localX < cell; localX++)
            {
                var u = (localX + 0.5f) / cell * 2f - 1f;
                var v = (local + 0.5f) / cell * 2f - 1f;
                var r = MathF.Sqrt(u * u + v * v);
                var mottle = ValueNoise(localX / 10f, local / 10f, seed);
                var edge = 0.68f + 0.12f * (ValueNoise(localX / 6f, local / 6f, seed + 3) - 0.5f);
                var rim = Smoothstep(RimStart, InteriorRadius, r);
                var tone = (0.85f + 0.3f * mottle) * (1f - 0.25f * MathF.Max(0f, 1f - r / InteriorRadius));
                var colour = Vector3.Lerp(FreshColour, RimColour, rim) * tone;
                if (r > RimStart && Hash(localX, local, seed + 7) > 0.88f)
                {
                    colour += new Vector3(40f);
                }

                var alpha = FreshAlpha * (1f - Smoothstep(edge, OuterRadius, r));
                if (r > 0.7f && r < OuterRadius && Hash(localX, local, seed + 11) > 0.998f)
                {
                    alpha = MathF.Max(alpha, 0.55f);
                    colour = RimColour;
                }

                if (r >= OuterRadius)
                {
                    alpha = 0f;
                }

                var index = ((cy * cell + local) * size + cx * cell + localX) * 4;
                pixels[index] = ToByte(colour.X);
                pixels[index + 1] = ToByte(colour.Y);
                pixels[index + 2] = ToByte(colour.Z);
                pixels[index + 3] = ToByte(alpha * 255f);
            }
        }
    }

    private static byte[] Downsample(byte[] source, int sourceSize, int targetSize)
    {
        var target = new byte[targetSize * targetSize * 4];
        var sums = new int[4];
        for (var y = 0; y < targetSize; y++)
        {
            var y0 = y * sourceSize / targetSize;
            var y1 = (y + 1) * sourceSize / targetSize;
            for (var x = 0; x < targetSize; x++)
            {
                var x0 = x * sourceSize / targetSize;
                var x1 = (x + 1) * sourceSize / targetSize;
                Array.Clear(sums, 0, sums.Length);
                var count = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var index = (sy * sourceSize + sx) * 4;
                        for (var channel = 0; channel < 4; channel++)
                        {
                            sums[channel] += source[index + channel];
                        }

                        count++;
                    }
                }

                var targetIndex = (y * targetSize + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    target[targetIndex + channel] = (byte)((sums[channel] + count / 2) / count);
                }
            }
        }

        return target;
    }

    private static float ValueNoise(float x, float y, uint seed)
    {
        var xi = (int)MathF.Floor(x);
        var yi = (int)MathF.Floor(y);
        var tx = Smoothstep(0f, 1f, x - xi);
        var ty = Smoothstep(0f, 1f, y - yi);
        var top = Mix(Hash(xi, yi, seed), Hash(xi + 1, yi, seed), tx);
        var bottom = Mix(Hash(xi, yi + 1, seed), Hash(xi + 1, yi + 1, seed), tx);
        return Mix(top, bottom, ty);
    }

    private static float Hash(int x, int y, uint seed)
    {
        unchecked
        {
            var h = (uint)x * 0x27d4eb2du ^ (uint)y * 0x165667b1u ^ seed;
            h ^= h >> 15;
            h *= 0x2c1b3c6du;
            h ^= h >> 12;
            h *= 0x297a2d39u;
            h ^= h >> 15;
            return h / 4294967296f;
        }
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);
}
