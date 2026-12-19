using System;

namespace Panopticon.Terrain;

/// <summary>Stable seedable hash and value noise for terrain deformation, no logic random draws.</summary>
internal static class TerrainNoise
{
    public static float ValueNoise(float x, float y, uint seed)
    {
        var xi = (int)MathF.Floor(x);
        var yi = (int)MathF.Floor(y);
        var tx = Smoothstep(0f, 1f, x - xi);
        var ty = Smoothstep(0f, 1f, y - yi);
        var top = Mix(Hash(xi, yi, seed), Hash(xi + 1, yi, seed), tx);
        var bottom = Mix(Hash(xi, yi + 1, seed), Hash(xi + 1, yi + 1, seed), tx);
        return Mix(top, bottom, ty);
    }

    public static float Hash(int x, int y, uint seed)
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

    public static float Smoothstep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;
}
