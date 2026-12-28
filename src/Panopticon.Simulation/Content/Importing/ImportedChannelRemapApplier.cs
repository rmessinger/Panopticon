#nullable enable

using System;

namespace Panopticon.Content.Importing;

/// <summary>
/// Pure RGBA8 channel rewrite for <see cref="ImportedChannelRemap"/>. The normal mapping reconstructs
/// Z from X and Y, matching the shader's decode of each stored channel as 2 x value - 1 (deep dive
/// section 4, "Channel findings").
/// </summary>
public static class ImportedChannelRemapApplier
{
    public static void Apply(ImportedChannelRemap remap, Span<byte> rgba, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (rgba.Length != checked(width * height * 4))
        {
            throw new ArgumentException(
                $"RGBA buffer holds {rgba.Length} bytes; {width} x {height} needs {width * height * 4}.",
                nameof(rgba));
        }

        switch (remap)
        {
            case ImportedChannelRemap.None:
                return;
            case ImportedChannelRemap.OcclusionFromAlpha:
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = rgba[i + 3];
                }

                return;
            case ImportedChannelRemap.NormalXInAlphaYInGreen:
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    ApplyNormal(rgba.Slice(i, 4));
                }

                return;
            case ImportedChannelRemap.MetallicFromRed:
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i + 2] = rgba[i];
                }

                return;
            case ImportedChannelRemap.NormalXInRedYInAlpha:
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    ApplyNormalXInRedYInAlpha(rgba.Slice(i, 4));
                }

                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(remap), remap, "Unknown channel remap.");
        }
    }

    private static void ApplyNormal(Span<byte> texel)
    {
        var x = texel[3] / 255.0f * 2.0f - 1.0f;
        var y = texel[1] / 255.0f * 2.0f - 1.0f;
        var z = MathF.Sqrt(MathF.Max(0.0f, 1.0f - x * x - y * y));
        texel[0] = ToByte((x + 1.0f) / 2.0f * 255.0f);
        texel[2] = ToByte((z + 1.0f) / 2.0f * 255.0f);
        texel[3] = 255;
    }

    private static void ApplyNormalXInRedYInAlpha(Span<byte> texel)
    {
        // X stays in red and Z stays in blue; Y moves from alpha into green. No reconstruction.
        texel[1] = texel[3];
        texel[3] = 255;
    }

    private static byte ToByte(float value)
    {
        return (byte)Math.Clamp(MathF.Round(value, MidpointRounding.ToEven), 0.0f, 255.0f);
    }
}
