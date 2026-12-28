#nullable enable

using System;
using System.Buffers.Binary;

namespace Panopticon.FileFormats.Pack;

/// <summary>Byte layout of an EMPIRE or NAPOLEON <c>.anim</c> clip, as decided by <see cref="WarscapeAnimLayout.Detect"/>.</summary>
public enum WarscapeAnimLayoutKind
{
    /// <summary>Frame rate first, 40 bytes per bone per frame (10 f32 plus 3 trailing f32), with bone names and an event block.</summary>
    Records40,

    /// <summary>Same header and event block as <see cref="Records40"/>, with 28 bytes per bone per frame.</summary>
    Records28,

    /// <summary>No bone names (i32 parents only), 28 bytes per bone per frame, and no event block.</summary>
    NoBoneNames,

    /// <summary>No candidate layout consumes the file exactly.</summary>
    Unrecognised,
}

/// <summary>
/// Layout detection for EMPIRE and NAPOLEON <c>.anim</c> clips. Each candidate is walked from offset 0 and accepted
/// only when the walk ends at EOF exactly. Every count is checked against the bytes that remain before anything is
/// multiplied or looped over, so a corrupt count is rejected without allocation.
/// </summary>
public static class WarscapeAnimLayout
{
    private const int HeaderBytes = 12;
    private const int FrameRateFirstRecordBytes = 40;
    private const int PosedRecordBytes = 28;
    private const int MinBoneBytes = 6;
    private const int MinEventBytes = 4;
    private const int MinStringBytes = 2;

    /// <summary>Layout of a clip that starts with the frame rate. A version word of 1 is not checked here.</summary>
    public static WarscapeAnimLayoutKind Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes)
        {
            return WarscapeAnimLayoutKind.Unrecognised;
        }

        if (WalksWithNames(data, FrameRateFirstRecordBytes))
        {
            return WarscapeAnimLayoutKind.Records40;
        }

        if (WalksWithNames(data, PosedRecordBytes))
        {
            return WarscapeAnimLayoutKind.Records28;
        }

        if (WalksWithoutNames(data))
        {
            return WarscapeAnimLayoutKind.NoBoneNames;
        }

        return WarscapeAnimLayoutKind.Unrecognised;
    }

    private static bool WalksWithNames(ReadOnlySpan<byte> data, int recordBytes)
    {
        long length = data.Length;
        uint boneCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8));
        long position = HeaderBytes;
        if (boneCount > (length - position) / MinBoneBytes)
        {
            return false;
        }

        for (uint b = 0; b < boneCount; b++)
        {
            if (position + 2 > length)
            {
                return false;
            }

            long characters = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((int)position));
            position += 2 + (2 * characters) + 4;
            if (position > length)
            {
                return false;
            }
        }

        if (position + 4 > length)
        {
            return false;
        }

        uint frameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)position));
        position += 4;
        long recordsPerFrame = (long)boneCount * recordBytes;
        if (recordsPerFrame > 0)
        {
            if (frameCount > (length - position) / recordsPerFrame)
            {
                return false;
            }

            position += frameCount * recordsPerFrame;
        }

        if (position + 4 > length)
        {
            return false;
        }

        uint eventCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)position));
        position += 4;
        if (eventCount > (length - position) / MinEventBytes)
        {
            return false;
        }

        for (uint e = 0; e < eventCount; e++)
        {
            if (position + 4 > length)
            {
                return false;
            }

            uint stringCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)position));
            position += 4;
            if (stringCount > (length - position) / MinStringBytes)
            {
                return false;
            }

            for (uint s = 0; s < stringCount; s++)
            {
                if (position + 2 > length)
                {
                    return false;
                }

                long characters = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice((int)position));
                position += 2 + (2 * characters);
                if (position > length)
                {
                    return false;
                }
            }
        }

        return position == length;
    }

    private static bool WalksWithoutNames(ReadOnlySpan<byte> data)
    {
        long length = data.Length;
        uint boneCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8));
        if (boneCount == 0 || boneCount > (length - HeaderBytes) / 4)
        {
            return false;
        }

        long position = HeaderBytes;
        for (uint b = 0; b < boneCount; b++)
        {
            int parent = BinaryPrimitives.ReadInt32LittleEndian(data.Slice((int)position));
            if (parent < -1 || parent >= boneCount)
            {
                return false;
            }

            position += 4;
        }

        if (position + 4 > length)
        {
            return false;
        }

        uint frameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)position));
        position += 4;
        long recordsPerFrame = (long)boneCount * PosedRecordBytes;
        if (frameCount > (length - position) / recordsPerFrame)
        {
            return false;
        }

        position += frameCount * recordsPerFrame;
        return position == length;
    }
}
