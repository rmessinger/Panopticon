#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>One bone of a clip. <see cref="ParentIndex"/> is -1 for a root.</summary>
public sealed record AnimBone(string Name, int ParentIndex);

/// <summary>Local transform of one bone in one frame: translation, then rotation about the origin.</summary>
public sealed record AnimLocalPose(Vector3 Translation, Quaternion Rotation);

/// <summary>
/// Reader for SHOGUN 2 animation clips: bone table, frame data, events, and bind-pose world transforms.
/// Two layouts are read. Version 1 starts with the version word 1 and stores 28 bytes per bone per frame.
/// The frame-rate-first layout (53 clips, all in data.pack) starts with the frame rate instead, and stores
/// 40 bytes per bone per frame; its last 12 bytes are not decoded and are skipped. Layout: deep dive
/// section 5. Events are decoded to their strings. Frame access and the bind pose are in
/// <see cref="GetLocalPose"/> and <see cref="ComputeWorldTransforms"/>; the animation importer builds on them.
/// </summary>
public sealed class AnimFile
{
    private const uint SupportedVersion = 1;
    private const int FrameBytesPerBone = 28;
    private const int FrameRateFirstBytesPerBone = 40;
    private const int VersionOneHeaderOffset = 4;
    private const int FrameRateFirstHeaderOffset = 0;

    private readonly byte[] _frames;

    private AnimFile(
        string path,
        float frameRate,
        float durationSeconds,
        IReadOnlyList<AnimBone> bones,
        int frameCount,
        IReadOnlyList<IReadOnlyList<string>> events,
        bool isFrameRateFirst,
        int recordBytes,
        byte[] frames)
    {
        Path = path;
        FrameRate = frameRate;
        DurationSeconds = durationSeconds;
        Bones = bones;
        FrameCount = frameCount;
        Events = events;
        IsFrameRateFirst = isFrameRateFirst;
        RecordBytes = recordBytes;
        _frames = frames;
    }

    public string Path { get; }

    public float FrameRate { get; }

    public float DurationSeconds { get; }

    public IReadOnlyList<AnimBone> Bones { get; }

    public int FrameCount { get; }

    /// <summary>Decoded event block: one entry per event, holding its strings in file order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Events { get; }

    public int EventCount => Events.Count;

    /// <summary>True for the layout with the frame rate at offset 0 and no version word.</summary>
    public bool IsFrameRateFirst { get; }

    /// <summary>Bytes per bone per frame in the file: 28 for version 1, 40 for the frame-rate-first layout.</summary>
    public int RecordBytes { get; }

    public static AnimFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        var data = ReadAll(stream);
        Require(data, path, 0, 4, "version");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (version == SupportedVersion)
        {
            return Parse(data, path, isFrameRateFirst: false);
        }

        try
        {
            return Parse(data, path, isFrameRateFirst: true);
        }
        catch (InvalidDataException ex)
        {
            throw new NotSupportedException(
                $"ANIM '{path}' has version {version} at offset 0; only version {SupportedVersion} and the " +
                "frame-rate-first layout are supported.",
                ex);
        }
    }

    /// <summary>Local transform of a bone in a frame, as stored (the quaternion is not normalized here).</summary>
    public AnimLocalPose GetLocalPose(int frameIndex, int boneIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frameIndex, FrameCount);
        ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(boneIndex, Bones.Count);

        var offset = checked((int)(((long)frameIndex * Bones.Count + boneIndex) * RecordBytes));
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
    /// The three trailing floats of a frame-rate-first record, which are not used for posing. Throws for version 1 clips,
    /// whose records have no trailing floats.
    /// </summary>
    public Vector3 GetFrameRateFirstVector(int frameIndex, int boneIndex)
    {
        if (!IsFrameRateFirst)
        {
            throw new InvalidOperationException(
                $"ANIM '{Path}' is a version {SupportedVersion} clip; its records have no frame-rate-first vector.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frameIndex, FrameCount);
        ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(boneIndex, Bones.Count);

        var offset = checked((int)(((long)frameIndex * Bones.Count + boneIndex) * RecordBytes)) + FrameBytesPerBone;
        var span = _frames.AsSpan(offset, 12);
        return new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(span),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(4)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(8)));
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

    private static AnimFile Parse(byte[] data, string path, bool isFrameRateFirst)
    {
        var headerOffset = isFrameRateFirst ? FrameRateFirstHeaderOffset : VersionOneHeaderOffset;
        var recordBytes = isFrameRateFirst ? FrameRateFirstBytesPerBone : FrameBytesPerBone;

        Require(data, path, headerOffset, 12, "header");
        var frameRate = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(headerOffset));
        var duration = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(headerOffset + 4));
        var boneCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(headerOffset + 8));

        long position = headerOffset + 12;
        var bones = new List<AnimBone>();
        var parentOffsets = new List<long>();
        for (var b = 0L; b < boneCount; b++)
        {
            Require(data, path, position, 2, $"bone {b} name length");
            var characters = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position));
            position += 2;
            Require(data, path, position, 2L * characters + 4, $"bone {b} name and parent");
            var name = Encoding.Unicode.GetString(data, (int)position, 2 * characters);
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

        var recordsPerFrame = (long)boneCount * recordBytes;
        var frameBytes = recordsPerFrame == 0
            ? 0L
            : frameCount > (data.Length - position) / recordsPerFrame
                ? data.Length - position + 1
                : (long)frameCount * recordsPerFrame;
        Require(data, path, position, frameBytes, $"frame data for {frameCount} frames of {boneCount} bones");
        var frames = data.AsSpan((int)position, (int)frameBytes).ToArray();
        position += frameBytes;

        Require(data, path, position, 4, "event count");
        var eventCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
        position += 4;
        var events = new List<IReadOnlyList<string>>();
        for (var e = 0L; e < eventCount; e++)
        {
            Require(data, path, position, 4, $"event {e} string count");
            var stringCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
            position += 4;
            var strings = new List<string>();
            for (var s = 0L; s < stringCount; s++)
            {
                Require(data, path, position, 2, $"event {e} string {s} length");
                var characters = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position));
                position += 2;
                Require(data, path, position, 2L * characters, $"event {e} string {s}");
                strings.Add(Encoding.Unicode.GetString(data, (int)position, 2 * characters));
                position += 2L * characters;
            }

            events.Add(strings);
        }

        // Version 1 clips may carry trailing bytes after the event block (14 cinematic clips do). The
        // frame-rate-first layout is only recognized when the walk reaches EOF exactly.
        if (isFrameRateFirst && position != data.Length)
        {
            throw new InvalidDataException(
                $"ANIM '{path}' frame-rate-first walk ends at offset {position}; the file has {data.Length} bytes.");
        }

        return new AnimFile(
            path,
            frameRate,
            duration,
            bones,
            checked((int)frameCount),
            events,
            isFrameRateFirst,
            recordBytes,
            frames);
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
