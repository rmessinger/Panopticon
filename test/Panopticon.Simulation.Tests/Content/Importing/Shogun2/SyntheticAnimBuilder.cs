using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Builds ANIM byte streams following deep dive section 5. The version is a parameter so a test can write an
/// unsupported version. Frames are one list of bone poses per frame. <c>frameRateFirst</c> writes the 53-clip
/// layout: no version word, and three undecoded floats after each 28-byte record (40 bytes per bone per frame).
/// Duration follows the measured rule <c>frames == round(duration x rate) + 1</c>.
/// </summary>
internal static class SyntheticAnimBuilder
{
    /// <summary>Values written in the undecoded slots of frame-rate-first records; a reader that misreads them fails.</summary>
    public static readonly float[] UndecodedFloats = { 1000.0f, -2.5f, 0.001f };

    public const float FrameRate = 20.0f;

    public static byte[] Build(
        IReadOnlyList<(string Name, int Parent)> bones,
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames,
        uint version = 1,
        IReadOnlyList<IReadOnlyList<string>>? events = null,
        bool frameRateFirst = false,
        byte[]? trailing = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        if (!frameRateFirst)
        {
            writer.Write(version);
        }

        writer.Write(FrameRate);
        writer.Write(Math.Max(frames.Count - 1, 0) / FrameRate);
        writer.Write((uint)bones.Count);
        foreach (var (name, parent) in bones)
        {
            WriteSized(writer, name);
            writer.Write(parent);
        }

        writer.Write((uint)frames.Count);
        foreach (var frame in frames)
        {
            foreach (var (translation, rotation) in frame)
            {
                writer.Write(translation.X);
                writer.Write(translation.Y);
                writer.Write(translation.Z);
                writer.Write(rotation.X);
                writer.Write(rotation.Y);
                writer.Write(rotation.Z);
                writer.Write(rotation.W);
                if (frameRateFirst)
                {
                    foreach (var value in UndecodedFloats)
                    {
                        writer.Write(value);
                    }
                }
            }
        }

        var eventList = events ?? Array.Empty<IReadOnlyList<string>>();
        writer.Write((uint)eventList.Count);
        foreach (var strings in eventList)
        {
            writer.Write((uint)strings.Count);
            foreach (var text in strings)
            {
                WriteSized(writer, text);
            }
        }

        if (trailing is not null)
        {
            writer.Write(trailing);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Keeps the first <paramref name="byteCount"/> bytes of a stream, for truncation tests.</summary>
    public static byte[] Truncate(byte[] bytes, int byteCount)
    {
        return bytes.AsSpan(0, byteCount).ToArray();
    }

    private static void WriteSized(BinaryWriter writer, string text)
    {
        writer.Write((ushort)text.Length);
        writer.Write(Encoding.Unicode.GetBytes(text));
    }
}
