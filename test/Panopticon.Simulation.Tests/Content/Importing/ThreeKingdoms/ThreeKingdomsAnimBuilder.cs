#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Writes synthetic THREE KINGDOMS .anim files for reader tests. Fields are written exactly as set, so tests can
/// build inconsistent clips on purpose. Counts are the list lengths except the two animated track counts.
/// </summary>
internal sealed class ThreeKingdomsAnimBuilder
{
    public uint Version { get; set; } = 7;
    public uint Kind { get; set; } = 1;
    public float FramesPerSecond { get; set; } = 20;
    public string SkeletonName { get; set; } = "test_skeleton";
    public List<string> ExtraNames { get; } = new();
    public float DurationSeconds { get; set; } = 1;
    public List<(string Name, int Parent)> Bones { get; } = new();
    public List<int> TranslationRemaps { get; } = new();
    public List<int> RotationRemaps { get; } = new();
    public List<Vector3> StaticTranslations { get; } = new();
    public List<(short X, short Y, short Z, short W)> StaticRotations { get; } = new();
    public int AnimatedTranslationCount { get; set; }
    public int AnimatedRotationCount { get; set; }
    public List<Frame> Frames { get; } = new();

    /// <summary>Creates a builder with the given bones and every remap set to absent.</summary>
    public static ThreeKingdomsAnimBuilder WithBones(params (string Name, int Parent)[] bones)
    {
        var builder = new ThreeKingdomsAnimBuilder();
        foreach ((string name, int parent) in bones)
        {
            builder.Bones.Add((name, parent));
            builder.TranslationRemaps.Add(-1);
            builder.RotationRemaps.Add(-1);
        }

        return builder;
    }

    public byte[] Build()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Version);
            writer.Write(Kind);
            writer.Write(FramesPerSecond);
            WriteString(writer, SkeletonName);
            writer.Write((uint)ExtraNames.Count);
            foreach (string extra in ExtraNames)
            {
                WriteString(writer, extra);
            }

            writer.Write(DurationSeconds);
            writer.Write((uint)Bones.Count);
            foreach ((string name, int parent) in Bones)
            {
                WriteString(writer, name);
                writer.Write(parent);
            }

            foreach (int remap in TranslationRemaps)
            {
                writer.Write(remap);
            }

            foreach (int remap in RotationRemaps)
            {
                writer.Write(remap);
            }

            writer.Write((uint)StaticTranslations.Count);
            writer.Write((uint)StaticRotations.Count);
            foreach (Vector3 translation in StaticTranslations)
            {
                WriteVector(writer, translation);
            }

            foreach ((short x, short y, short z, short w) in StaticRotations)
            {
                WriteRotation(writer, x, y, z, w);
            }

            writer.Write((uint)AnimatedTranslationCount);
            writer.Write((uint)AnimatedRotationCount);
            writer.Write((uint)Frames.Count);
            foreach (Frame frame in Frames)
            {
                foreach (Vector3 translation in frame.Translations)
                {
                    WriteVector(writer, translation);
                }

                foreach ((short x, short y, short z, short w) in frame.Rotations)
                {
                    WriteRotation(writer, x, y, z, w);
                }
            }
        }

        return stream.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static void WriteRotation(BinaryWriter writer, short x, short y, short z, short w)
    {
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
        writer.Write(w);
    }

    /// <summary>One frame: animated translations then animated rotations, in track order.</summary>
    public sealed class Frame
    {
        public List<Vector3> Translations { get; } = new();
        public List<(short X, short Y, short Z, short W)> Rotations { get; } = new();
    }
}
