using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Builds version 1 ANIM byte streams following deep dive section 5. The version is a parameter so a test
/// can write an unsupported version. Frames are one list of bone poses per frame.
/// </summary>
internal static class SyntheticAnimBuilder
{
    public static byte[] Build(
        IReadOnlyList<(string Name, int Parent)> bones,
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames,
        uint version = 1,
        IReadOnlyList<IReadOnlyList<string>>? events = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(version);
        writer.Write(20.0f);
        writer.Write(frames.Count / 20.0f);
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
