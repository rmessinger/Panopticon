using System.IO;

namespace Panopticon.FileFormats.W3d;

public sealed record W3dUnknownChunk(uint RawChunkType, uint RawSizeWord, byte[] Data) : W3dChunk((W3dChunkType)RawChunkType)
{
    internal override void WriteTo(BinaryWriter writer)
    {
        writer.Write(RawChunkType);
        writer.Write(RawSizeWord);
        writer.Write(Data);
    }

    protected override void WriteToOverride(BinaryWriter writer)
    {
        writer.Write(Data);
    }
}
