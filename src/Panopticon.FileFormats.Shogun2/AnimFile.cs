#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>One bone of a version 1 clip. <see cref="ParentIndex"/> is -1 for a root.</summary>
public sealed record AnimBone(string Name, int ParentIndex);

/// <summary>Local transform of one bone in one frame: translation, then rotation about the origin.</summary>
public sealed record AnimLocalPose(Vector3 Translation, Quaternion Rotation);

/// <summary>
/// Minimal reader for SHOGUN 2 version 1 animation clips: bone table, frame data, and bind-pose
/// world transforms. Layout: deep dive section 5 and the animation reader notes in section 4
/// ("Reference clips"). Events are walked and bounds-checked but not decoded. WI-C12b-04 adds the
/// header, bone table, and frame access needed for the bind pose; WI-C12c-02 extends it into the
/// animation reader.
/// </summary>
public sealed class AnimFile
{
    private const uint SupportedVersion = 1;
    private const int FrameBytesPerBone = 28;

    private readonly byte[] _frames;

    private AnimFile(
        string path,
        float frameRate,
        float durationSeconds,
        IReadOnlyList<AnimBone> bones,
        int frameCount,
        int eventCount,
        byte[] frames)
    {
        Path = path;
        FrameRate = frameRate;
        DurationSeconds = durationSeconds;
        Bones = bones;
        FrameCount = frameCount;
        EventCount = eventCount;
        _frames = frames;
    }

    public string Path { get; }

    public float FrameRate { get; }

    public float DurationSeconds { get; }

    public IReadOnlyList<AnimBone> Bones { get; }

    public int FrameCount { get; }

    public int EventCount { get; }

    public static AnimFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        var data = ReadAll(stream);
        Require(data, path, 0, 4, "version");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (version != SupportedVersion)
        {
            throw new NotSupportedException(
                $"ANIM '{path}' has version {version} at offset 0; only version {SupportedVersion} is supported.");
        }

        Require(data, path, 4, 12, "header");
        var frameRate = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(4));
        var duration = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(8));
        var boneCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));

        long position = 16;
        var bones = new List<AnimBone>();
        var parentOffsets = new List<long>();
        for (var b = 0; b < boneCount; b++)
        {
            Require(data, path, position, 2, $"bone {b} name length");
            var characters = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position));
            position += 2;
            Require(data, path, position, 2L * characters + 4, $"bone {b} name and parent");
            var name = System.Text.Encoding.Unicode.GetString(data, (int)position, 2 * characters);
            position += 2L * characters;
            parentOffsets.Add(position);
            var parent = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)position));
            position += 4;
            bones.Add(new AnimBone(name, parent));
        }

        ValidateParents(path, bones, parentOffsets);

        Require(data, path, position, 4, "frame count");
        var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
        position += 4;

        var frameBytes = (long)frameCount * boneCount * FrameBytesPerBone;
        Require(data, path, position, frameBytes, $"frame data for {frameCount} frames of {boneCount} bones");
        var frames = data.AsSpan((int)position, (int)frameBytes).ToArray();
        position += frameBytes;

        Require(data, path, position, 4, "event count");
        var eventCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
        position += 4;
        for (var e = 0; e < eventCount; e++)
        {
            Require(data, path, position, 4, $"event {e} string count");
            var stringCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
            position += 4;
            for (var s = 0; s < stringCount; s++)
            {
                Require(data, path, position, 2, $"event {e} string {s} length");
                var characters = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position));
                position += 2;
                Require(data, path, position, 2L * characters, $"event {e} string {s}");
                position += 2L * characters;
            }
        }

        return new AnimFile(
            path,
            frameRate,
            duration,
            bones,
            checked((int)frameCount),
            checked((int)eventCount),
            frames);
    }

    /// <summary>Local transform of a bone in a frame, as stored (the quaternion is not normalized here).</summary>
    public AnimLocalPose GetLocalPose(int frameIndex, int boneIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frameIndex, FrameCount);
        ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(boneIndex, Bones.Count);

        var offset = (frameIndex * Bones.Count + boneIndex) * FrameBytesPerBone;
        var span = _frames.AsSpan(offset, FrameBytesPerBone);
        var translation = new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(span),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(4)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(8)));
        var rotation = new Quaternion(
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(12)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(16)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(20)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(24)));
        return new AnimLocalPose(translation, rotation);
    }

    /// <summary>
    /// World matrix per bone for a frame, in row-vector form (point * matrix). Each local matrix is the
    /// normalized rotation followed by the translation, and each world matrix is local * parent world.
    /// Deep dive section 4, "Skinning storage"; the oracle is <c>skin_check.py</c>.
    /// </summary>
    public IReadOnlyList<Matrix4x4> ComputeWorldTransforms(int frameIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frameIndex, FrameCount);

        var worlds = new Matrix4x4[Bones.Count];
        var computed = new bool[Bones.Count];
        for (var b = 0; b < Bones.Count; b++)
        {
            ComputeWorld(frameIndex, b, worlds, computed);
        }

        return worlds;
    }

    private void ComputeWorld(int frameIndex, int boneIndex, Matrix4x4[] worlds, bool[] computed)
    {
        if (computed[boneIndex])
        {
            return;
        }

        var pose = GetLocalPose(frameIndex, boneIndex);
        var local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(pose.Rotation))
            * Matrix4x4.CreateTranslation(pose.Translation);
        var parent = Bones[boneIndex].ParentIndex;
        if (parent < 0)
        {
            worlds[boneIndex] = local;
        }
        else
        {
            ComputeWorld(frameIndex, parent, worlds, computed);
            worlds[boneIndex] = local * worlds[parent];
        }

        computed[boneIndex] = true;
    }

    private static void ValidateParents(string path, IReadOnlyList<AnimBone> bones, IReadOnlyList<long> parentOffsets)
    {
        for (var b = 0; b < bones.Count; b++)
        {
            var parent = bones[b].ParentIndex;
            if (parent != -1 && (parent < 0 || parent >= bones.Count))
            {
                throw new InvalidDataException(
                    $"ANIM '{path}' bone {b} at offset {parentOffsets[b]} has parent index {parent}; " +
                    $"it must be -1 or below the bone count {bones.Count}.");
            }
        }

        for (var b = 0; b < bones.Count; b++)
        {
            var parent = bones[b].ParentIndex;
            var steps = 0;
            for (var p = parent; p != -1; p = bones[p].ParentIndex)
            {
                if (++steps > bones.Count)
                {
                    throw new InvalidDataException(
                        $"ANIM '{path}' bone {b} at offset {parentOffsets[b]} is in a parent cycle.");
                }
            }
        }
    }

    private static void Require(byte[] data, string path, long offset, long length, string what)
    {
        if (offset < 0 || offset + length > data.Length)
        {
            throw new InvalidDataException(
                $"ANIM '{path}' is truncated at offset {offset}: {what} needs {length} bytes; the file has {data.Length}.");
        }
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
