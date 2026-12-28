using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Writes EMPIRE and NAPOLEON <c>.anim</c> bytes for synthetic tests. The default is the frame-rate-first layout
/// (40 bytes per bone per frame). The count fields can be overridden to write absurd values.
/// </summary>
internal static class WarscapeAnimBuilder
{
    public const float FrameRate = 20.0f;

    /// <summary>Trailing floats written at frame 0; the measured value on every installed clip.</summary>
    public static readonly Vector3 FrameZeroTrailing = new(0.001f, 0.001f, 0.001f);

    public static byte[] Build(
        IReadOnlyList<(string Name, int Parent)> bones,
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames,
        WarscapeAnimLayoutKind layout = WarscapeAnimLayoutKind.Records40,
        IReadOnlyList<IReadOnlyList<string>>? events = null,
        float frameRate = FrameRate,
        float? duration = null,
        uint? version = null,
        uint? boneCountField = null,
        uint? frameCountField = null,
        uint? eventCountField = null)
    {
        ArgumentNullException.ThrowIfNull(bones);
        ArgumentNullException.ThrowIfNull(frames);
        if (layout == WarscapeAnimLayoutKind.Unrecognised)
        {
            throw new ArgumentOutOfRangeException(nameof(layout), layout, "Only writable layouts are accepted.");
        }

        var noEvents = layout == WarscapeAnimLayoutKind.NoBoneNames;
        var eventList = noEvents ? Array.Empty<IReadOnlyList<string>>() : events ?? Array.Empty<IReadOnlyList<string>>();
        var frameDuration = duration ?? Math.Max(frames.Count - 1, 0) / frameRate;

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            if (version is { } word)
            {
                writer.Write(word);
            }

            writer.Write(frameRate);
            writer.Write(frameDuration);
            writer.Write(boneCountField ?? (uint)bones.Count);
            foreach ((string name, int parent) in bones)
            {
                if (layout == WarscapeAnimLayoutKind.NoBoneNames)
                {
                    writer.Write(parent);
                    continue;
                }

                WriteSized(writer, name);
                writer.Write(parent);
            }

            writer.Write(frameCountField ?? (uint)frames.Count);
            var trailing = layout == WarscapeAnimLayoutKind.Records40 && version is null;
            for (var f = 0; f < frames.Count; f++)
            {
                foreach ((Vector3 translation, Quaternion rotation) in frames[f])
                {
                    writer.Write(translation.X);
                    writer.Write(translation.Y);
                    writer.Write(translation.Z);
                    writer.Write(rotation.X);
                    writer.Write(rotation.Y);
                    writer.Write(rotation.Z);
                    writer.Write(rotation.W);
                    if (trailing)
                    {
                        Vector3 vector = f == 0 ? FrameZeroTrailing : new Vector3(0.5f, -0.25f, 1.0f);
                        writer.Write(vector.X);
                        writer.Write(vector.Y);
                        writer.Write(vector.Z);
                    }
                }
            }

            if (noEvents)
            {
                writer.Flush();
                return stream.ToArray();
            }

            writer.Write(eventCountField ?? (uint)eventList.Count);
            foreach (IReadOnlyList<string> strings in eventList)
            {
                writer.Write((uint)strings.Count);
                foreach (string text in strings)
                {
                    WriteSized(writer, text);
                }
            }
        }

        return stream.ToArray();
    }

    /// <summary>Keeps the first <paramref name="byteCount"/> bytes, for truncation tests.</summary>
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
