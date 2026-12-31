using System.Collections.Generic;
using System.IO;

namespace Panopticon.FileFormats.W3d;

/// <param name="TimeCodes">Frame numbers, with the flag bit masked off.</param>
/// <param name="NonInterpolatedMovement">Per key: bit 15 of the stored 16-bit time code.</param>
/// <param name="Padding">Alignment word written after the time codes when their count is odd.</param>
/// <param name="Values">Per key values.</param>
public sealed record W3dMotionChannelTimeCodedData(
    ushort[] TimeCodes,
    bool[] NonInterpolatedMovement,
    ushort Padding,
    W3dAnimationChannelDatum[] Values) : IW3dMotionChannelData
{
    private const ushort NonInterpolatedMovementBit = 0x8000;
    private const ushort FrameMask = 0x7FFF;

    public static W3dMotionChannelTimeCodedData Parse(BinaryReader reader, ushort numTimeCodes, W3dAnimationChannelType channelType)
    {
        var timeCodes = new ushort[numTimeCodes];
        var nonInterpolatedMovement = new bool[numTimeCodes];
        for (var i = 0; i < numTimeCodes; i++)
        {
            var stored = reader.ReadUInt16();
            timeCodes[i] = (ushort)(stored & FrameMask);
            nonInterpolatedMovement[i] = (stored & NonInterpolatedMovementBit) != 0;
        }

        ushort padding = 0;
        if (numTimeCodes % 2 != 0)
        {
            // Align to 4-byte boundary.
            padding = reader.ReadUInt16();
        }

        var data = new W3dAnimationChannelDatum[numTimeCodes];
        for (var i = 0; i < numTimeCodes; i++)
        {
            data[i] = W3dAnimationChannelDatum.Parse(reader, channelType);
        }

        return new W3dMotionChannelTimeCodedData(timeCodes, nonInterpolatedMovement, padding, data);
    }

    public IEnumerable<W3dKeyframeWithValue> GetKeyframesWithValues(W3dMotionChannel channel)
    {
        for (var i = 0; i < TimeCodes.Length; i++)
        {
            yield return new W3dKeyframeWithValue(TimeCodes[i], Values[i]);
        }
    }

    public void WriteTo(BinaryWriter writer, W3dAnimationChannelType channelType)
    {
        for (var i = 0; i < TimeCodes.Length; i++)
        {
            var stored = (ushort)(TimeCodes[i] | (NonInterpolatedMovement[i] ? NonInterpolatedMovementBit : 0));
            writer.Write(stored);
        }

        if (TimeCodes.Length % 2 != 0)
        {
            // Align to 4-byte boundary.
            writer.Write(Padding);
        }

        for (var i = 0; i < Values.Length; i++)
        {
            Values[i].WriteTo(writer, channelType);
        }
    }
}
