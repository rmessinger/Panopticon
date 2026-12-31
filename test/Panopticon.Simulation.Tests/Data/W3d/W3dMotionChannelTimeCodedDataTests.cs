using System.Collections.Generic;
using System.IO;
using Panopticon.Content.Importing.W3d;
using Panopticon.FileFormats.W3d;
using Xunit;

namespace Panopticon.Tests.Data.W3d;

public sealed class W3dMotionChannelTimeCodedDataTests
{
    // Keys: time code 0x8003 (frame 3, bit 15 set), time code 0x0005 (frame 5), then two identity quaternions.
    private static readonly byte[] KeyBytes = BuildKeyBytes();

    [Fact]
    public void Parse_MasksBit15IntoFlag_AndWriteToRestoresBytes()
    {
        using var input = new MemoryStream(KeyBytes);
        using var reader = new BinaryReader(input);

        var parsed = W3dMotionChannelTimeCodedData.Parse(reader, 2, W3dAnimationChannelType.Quaternion);

        Assert.Equal(new ushort[] { 3, 5 }, parsed.TimeCodes);
        Assert.Equal(new[] { true, false }, parsed.NonInterpolatedMovement);

        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output))
        {
            parsed.WriteTo(writer, W3dAnimationChannelType.Quaternion);
            writer.Flush();
        }

        Assert.Equal(KeyBytes, output.ToArray());
    }

    [Fact]
    public void ImportedChannel_UsesMaskedFrameTimesInOrder()
    {
        using var input = new MemoryStream(KeyBytes);
        using var reader = new BinaryReader(input);
        var data = W3dMotionChannelTimeCodedData.Parse(reader, 2, W3dAnimationChannelType.Quaternion);

        var channel = new W3dMotionChannel(
            Pivot: 0,
            DeltaType: W3dMotionChannelDeltaType.TimeCoded,
            VectorLength: 4,
            ChannelType: W3dAnimationChannelType.Quaternion,
            NumTimeCodes: 2,
            Data: data);
        var file = new W3dFile(
            "art/w3d/test.w3d",
            [
                new W3dCompressedAnimation(
                    new W3dCompressedAnimationHeader(0, "Run", "HV", NumFrames: 10, FrameRate: 5, W3dCompressedAnimationFlavor.TimeCoded),
                    [],
                    [],
                    [],
                    [channel]),
            ],
            [],
            new Dictionary<string, W3dChunk>(),
            Hierarchy: null,
            HLod: null);

        var imported = W3dAnimationImporter.Convert(file);

        var keyframes = Assert.Single(imported!.Channels).Keyframes;
        Assert.Equal(2, keyframes.Count);
        Assert.Equal(3.0 / 5.0, keyframes[0].Time.TotalSeconds, 6);
        Assert.Equal(5.0 / 5.0, keyframes[1].Time.TotalSeconds, 6);
    }

    private static byte[] BuildKeyBytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write((ushort)0x8003);
            writer.Write((ushort)0x0005);
            for (var key = 0; key < 2; key++)
            {
                writer.Write(0f);
                writer.Write(0f);
                writer.Write(0f);
                writer.Write(1f);
            }

            writer.Flush();
        }

        return stream.ToArray();
    }
}
