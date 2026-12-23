#nullable enable

using System;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// sRGB transfer functions for the tint bake. Byte to linear is a 256-entry table. Linear to byte is a 65536-entry
/// table indexed by the linear value quantised to 1/65535; that step is finer than the gap between adjacent bytes
/// at every level, so <c>LinearToSrgbByte(SrgbByteToLinear(b)) == b</c> for all b.
/// </summary>
internal static class Shogun2ColourSpace
{
    private const int EncodeSteps = 65535;

    private static readonly float[] ByteToLinearTable = BuildByteToLinear();
    private static readonly byte[] LinearToByteTable = BuildLinearToByte();

    public static float SrgbByteToLinear(byte value)
    {
        return ByteToLinearTable[value];
    }

    public static byte LinearToSrgbByte(float linear)
    {
        var clamped = Math.Clamp(linear, 0f, 1f);
        return LinearToByteTable[(int)(clamped * EncodeSteps + 0.5f)];
    }

    private static float[] BuildByteToLinear()
    {
        var table = new float[256];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (float)SrgbToLinearExact(i / 255.0);
        }

        return table;
    }

    private static byte[] BuildLinearToByte()
    {
        var table = new byte[EncodeSteps + 1];
        for (var i = 0; i < table.Length; i++)
        {
            var srgb = LinearToSrgbExact(i / (double)EncodeSteps) * 255.0;
            table[i] = (byte)Math.Clamp(Math.Round(srgb), 0.0, 255.0);
        }

        return table;
    }

    /// <summary>IEC 61966-2-1 sRGB decoding of a value in 0 to 1.</summary>
    private static double SrgbToLinearExact(double encoded)
    {
        return encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
    }

    /// <summary>IEC 61966-2-1 sRGB encoding of a linear value in 0 to 1.</summary>
    private static double LinearToSrgbExact(double linear)
    {
        return linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
    }
}
