#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Reads THREE KINGDOMS .anim version 7 clips in memory. Every byte must decode: truncation, trailing bytes,
/// invalid remaps, invalid bone hierarchies and non-finite values are rejected. Stored rotations are kept raw;
/// an all-zero quaternion is rejected only when a remap references it, at access time.
/// Remap values: -1 absent; 0..9999 animated track index; 10000 and above static index (value minus 10000).
/// Static values are clip-local, not bind pose. Rotations are int16 x, y, z, w scaled by 1/32767 and normalized on access.
/// </summary>
public sealed class ThreeKingdomsAnimFile
{
    /// <summary>The only .anim version this reader decodes.</summary>
    public const uint SupportedVersion = 7;

    /// <summary>Remap value for a bone channel with no track.</summary>
    public const int AbsentRemap = -1;

    /// <summary>First remap value that selects a static track. The static index is the remap value minus this base.</summary>
    public const int StaticRemapBase = 10000;

    private const int MaxFrameCount = 1_000_000;
    private const float RotationScale = 32767f;
    private const int TranslationBytes = 12;
    private const int RotationBytes = 8;

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; private init; } = string.Empty;

    /// <summary>File version. Always <see cref="SupportedVersion"/> for a decoded file.</summary>
    public uint Version { get; private init; }

    /// <summary>Clip kind word. Its meaning is not decoded here.</summary>
    public uint Kind { get; private init; }

    /// <summary>Sample rate. Measured installed clips use 10, 20, 30 and 60.</summary>
    public float FramesPerSecond { get; private init; }

    /// <summary>Skeleton name stored in the clip header.</summary>
    public string SkeletonName { get; private init; } = string.Empty;

    /// <summary>Extra ASCII strings from the header, in file order.</summary>
    public IReadOnlyList<string> ExtraNames { get; private init; } = Array.Empty<string>();

    /// <summary>Clip duration in seconds.</summary>
    public float DurationSeconds { get; private init; }

    /// <summary>Number of bones.</summary>
    public int BoneCount => BoneNames.Count;

    /// <summary>Bone names in file order. Names are non-empty. Duplicates are preserved; binding must reject ambiguous names.</summary>
    public IReadOnlyList<string> BoneNames { get; private init; } = Array.Empty<string>();

    /// <summary>Parent bone index per bone, -1 for a root. Every parent precedes its child.</summary>
    public IReadOnlyList<int> ParentIndices { get; private init; } = Array.Empty<int>();

    /// <summary>Raw translation remap per bone: <see cref="AbsentRemap"/>, an animated index, or <see cref="StaticRemapBase"/> plus a static index.</summary>
    public IReadOnlyList<int> TranslationRemaps { get; private init; } = Array.Empty<int>();

    /// <summary>Raw rotation remap per bone, with the same encoding as <see cref="TranslationRemaps"/>.</summary>
    public IReadOnlyList<int> RotationRemaps { get; private init; } = Array.Empty<int>();

    /// <summary>Number of frames stored in the clip.</summary>
    public int FrameCount { get; private init; }

    /// <summary>Number of static translation values.</summary>
    public int StaticTranslationCount { get; private init; }

    /// <summary>Number of static rotation values.</summary>
    public int StaticRotationCount { get; private init; }

    /// <summary>Number of animated translation tracks per frame.</summary>
    public int AnimatedTranslationCount { get; private init; }

    /// <summary>Number of animated rotation tracks per frame.</summary>
    public int AnimatedRotationCount { get; private init; }

    private Vector3[] StaticTranslationValues { get; init; } = Array.Empty<Vector3>();
    /// <summary>Raw int16 x, y, z, w per static rotation, four entries each.</summary>
    private short[] StaticRotationValues { get; init; } = Array.Empty<short>();

    /// <summary>Animated translations, frame-major: index is frame * AnimatedTranslationCount + track.</summary>
    private Vector3[] AnimatedTranslationValues { get; init; } = Array.Empty<Vector3>();

    /// <summary>Animated rotations, frame-major: index is frame * AnimatedRotationCount + track.</summary>
    private short[] AnimatedRotationValues { get; init; } = Array.Empty<short>();

    /// <summary>Reads a clip from a stream, including non-seekable streams.</summary>
    public static ThreeKingdomsAnimFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Parse(memory.ToArray(), path);
    }

    /// <summary>
    /// Gets a bone's translation in a frame. Returns false when the bone has no translation track.
    /// Static tracks return the same value for every frame.
    /// </summary>
    public bool TryGetTranslation(int bone, int frame, out Vector3 translation)
    {
        ValidateIndices(bone, frame);
        int remap = TranslationRemaps[bone];
        if (remap == AbsentRemap)
        {
            translation = Vector3.Zero;
            return false;
        }

        translation = remap >= StaticRemapBase
            ? StaticTranslationValues[remap - StaticRemapBase]
            : AnimatedTranslationValues[frame * AnimatedTranslationCount + remap];
        return true;
    }

    /// <summary>
    /// Gets a bone's normalized rotation in a frame. Returns false when the bone has no rotation track.
    /// Static tracks return the same value for every frame. Throws when the referenced stored quaternion is all zero;
    /// unreferenced stored quaternions are never checked.
    /// </summary>
    public bool TryGetRotation(int bone, int frame, out Quaternion rotation)
    {
        ValidateIndices(bone, frame);
        int remap = RotationRemaps[bone];
        if (remap == AbsentRemap)
        {
            rotation = Quaternion.Identity;
            return false;
        }

        bool isStatic = remap >= StaticRemapBase;
        int trackIndex = isStatic ? remap - StaticRemapBase : frame * AnimatedRotationCount + remap;
        short[] raw = isStatic ? StaticRotationValues : AnimatedRotationValues;
        int offset = trackIndex * 4;
        short x = raw[offset];
        short y = raw[offset + 1];
        short z = raw[offset + 2];
        short w = raw[offset + 3];
        if (x == 0 && y == 0 && z == 0 && w == 0)
        {
            string selected = isStatic
                ? $"static rotation {remap - StaticRemapBase}"
                : $"animated rotation track {remap}";
            throw new InvalidDataException(
                $"THREE KINGDOMS .anim '{Path}': bone {bone} '{BoneNames[bone]}' rotation at frame {frame} selects {selected}, which is the all-zero quaternion.");
        }

        rotation = Quaternion.Normalize(new Quaternion(
            x / RotationScale,
            y / RotationScale,
            z / RotationScale,
            w / RotationScale));
        return true;
    }

    private void ValidateIndices(int bone, int frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bone);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(bone, BoneCount);
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frame, FrameCount);
    }

    private static ThreeKingdomsAnimFile Parse(byte[] data, string path)
    {
        var cursor = new Cursor(data, path);
        uint version = cursor.ReadUInt32("version");
        if (version != SupportedVersion)
        {
            throw new NotSupportedException($"'{path}' has .anim version {version} at offset 0; supported version is {SupportedVersion}.");
        }

        uint kind = cursor.ReadUInt32("kind");
        int fpsOffset = cursor.Position;
        float framesPerSecond = cursor.ReadSingle("frames per second");
        if (!float.IsFinite(framesPerSecond) || framesPerSecond <= 0)
        {
            throw Invalid(path, $"frames per second {framesPerSecond} at offset {fpsOffset} must be finite and positive.");
        }

        string skeletonName = cursor.ReadAsciiString("skeleton name");
        uint extraCount = cursor.ReadUInt32("extra count");
        cursor.RequireElements(extraCount, 2, "extra names");
        var extraNames = new string[(int)extraCount];
        for (int extra = 0; extra < extraNames.Length; extra++)
        {
            extraNames[extra] = cursor.ReadAsciiString("extra name");
        }

        int durationOffset = cursor.Position;
        float duration = cursor.ReadSingle("duration");
        if (!float.IsFinite(duration) || duration < 0)
        {
            throw Invalid(path, $"duration {duration} at offset {durationOffset} must be finite and non-negative.");
        }

        uint boneCount = cursor.ReadUInt32("bone count");
        cursor.RequireElements(boneCount, 7, "bone table");
        var boneNames = new string[(int)boneCount];
        var parents = new int[(int)boneCount];
        var parentOffsets = new int[(int)boneCount];
        for (int bone = 0; bone < boneNames.Length; bone++)
        {
            int nameOffset = cursor.Position;
            boneNames[bone] = cursor.ReadAsciiString("bone name");
            if (boneNames[bone].Length == 0)
            {
                throw Invalid(path, $"bone {bone} name at offset {nameOffset} is empty.");
            }

            parentOffsets[bone] = cursor.Position;
            parents[bone] = cursor.ReadInt32("bone parent");
        }

        ValidateHierarchy(path, boneNames, parents, parentOffsets);

        int translationRemapOffset = cursor.Position;
        int[] translationRemaps = ReadInt32Table(cursor, boneNames.Length, "translation remap");
        int rotationRemapOffset = cursor.Position;
        int[] rotationRemaps = ReadInt32Table(cursor, boneNames.Length, "rotation remap");

        uint staticTranslationCount = cursor.ReadUInt32("static translation count");
        uint staticRotationCount = cursor.ReadUInt32("static rotation count");
        cursor.RequireElements(staticTranslationCount, TranslationBytes, "static translations");
        var staticTranslations = new Vector3[(int)staticTranslationCount];
        for (int index = 0; index < staticTranslations.Length; index++)
        {
            int at = cursor.Position;
            staticTranslations[index] = cursor.ReadVector3("static translation");
            if (!IsFinite(staticTranslations[index]))
            {
                throw Invalid(path, $"static translation {index} at offset {at} is not finite.");
            }
        }

        cursor.RequireElements(staticRotationCount, RotationBytes, "static rotations");
        var staticRotations = new short[(int)staticRotationCount * 4];
        for (int index = 0; index < (int)staticRotationCount; index++)
        {
            ReadRawRotation(cursor, staticRotations, index * 4);
        }

        uint animatedTranslationCount = cursor.ReadUInt32("animated translation count");
        uint animatedRotationCount = cursor.ReadUInt32("animated rotation count");
        int frameCountOffset = cursor.Position;
        uint frameCount = cursor.ReadUInt32("frame count");
        if (frameCount == 0)
        {
            throw Invalid(path, $"has no frames; frame count is 0 at offset {frameCountOffset}.");
        }

        if (frameCount > MaxFrameCount)
        {
            throw Invalid(path, $"frame count {frameCount} at offset {frameCountOffset} exceeds the {MaxFrameCount} frame limit.");
        }

        long frameBytes = (long)animatedTranslationCount * TranslationBytes + (long)animatedRotationCount * RotationBytes;
        cursor.RequireElements(frameCount, frameBytes, "animated frames");
        int frames = (int)frameCount;
        int translationTracks = (int)animatedTranslationCount;
        int rotationTracks = (int)animatedRotationCount;
        var animatedTranslations = new Vector3[(long)frames * translationTracks];
        var animatedRotations = new short[(int)((long)frames * rotationTracks * 4)];
        for (int frame = 0; frame < frames; frame++)
        {
            for (int track = 0; track < translationTracks; track++)
            {
                int at = cursor.Position;
                Vector3 translation = cursor.ReadVector3("animated translation");
                if (!IsFinite(translation))
                {
                    throw Invalid(path, $"animated translation frame {frame} track {track} at offset {at} is not finite.");
                }

                animatedTranslations[frame * translationTracks + track] = translation;
            }

            for (int track = 0; track < rotationTracks; track++)
            {
                ReadRawRotation(cursor, animatedRotations, (frame * rotationTracks + track) * 4);
            }
        }

        if (cursor.Remaining != 0)
        {
            throw Invalid(path, $"has {cursor.Remaining} trailing bytes at offset {cursor.Position}; the clip must end after its last frame.");
        }

        ValidateRemaps(path, boneNames, translationRemaps, translationRemapOffset, "translation", translationTracks, (int)staticTranslationCount);
        ValidateRemaps(path, boneNames, rotationRemaps, rotationRemapOffset, "rotation", rotationTracks, (int)staticRotationCount);

        return new ThreeKingdomsAnimFile
        {
            Path = path,
            Version = version,
            Kind = kind,
            FramesPerSecond = framesPerSecond,
            SkeletonName = skeletonName,
            ExtraNames = Array.AsReadOnly(extraNames),
            DurationSeconds = duration,
            BoneNames = Array.AsReadOnly(boneNames),
            ParentIndices = Array.AsReadOnly(parents),
            TranslationRemaps = Array.AsReadOnly(translationRemaps),
            RotationRemaps = Array.AsReadOnly(rotationRemaps),
            FrameCount = frames,
            StaticTranslationCount = staticTranslations.Length,
            StaticRotationCount = (int)staticRotationCount,
            AnimatedTranslationCount = translationTracks,
            AnimatedRotationCount = rotationTracks,
            StaticTranslationValues = staticTranslations,
            StaticRotationValues = staticRotations,
            AnimatedTranslationValues = animatedTranslations,
            AnimatedRotationValues = animatedRotations,
        };
    }

    private static int[] ReadInt32Table(Cursor cursor, int count, string field)
    {
        cursor.RequireElements(count, 4, field + " table");
        var values = new int[count];
        for (int index = 0; index < count; index++)
        {
            values[index] = cursor.ReadInt32(field);
        }

        return values;
    }

    private static void ValidateHierarchy(string path, string[] names, int[] parents, int[] parentOffsets)
    {
        int boneCount = names.Length;
        for (int bone = 0; bone < boneCount; bone++)
        {
            int parent = parents[bone];
            if (parent < -1 || parent >= boneCount)
            {
                throw Invalid(path, $"bone {bone} '{names[bone]}' parent {parent} at offset {parentOffsets[bone]} is outside -1..{boneCount - 1}.");
            }

            if (parent == bone)
            {
                throw Invalid(path, $"bone {bone} '{names[bone]}' parent at offset {parentOffsets[bone]} is itself.");
            }
        }

        for (int bone = 0; bone < boneCount; bone++)
        {
            int steps = 0;
            for (int current = bone; current != -1; current = parents[current])
            {
                if (++steps > boneCount)
                {
                    throw Invalid(path, $"bone {bone} '{names[bone]}' is in a parent cycle.");
                }
            }
        }

        for (int bone = 0; bone < boneCount; bone++)
        {
            int parent = parents[bone];
            if (parent > bone)
            {
                throw Invalid(path, $"bone {bone} '{names[bone]}' parent {parent} at offset {parentOffsets[bone]} must precede its child; forward references are rejected.");
            }
        }
    }

    private static void ValidateRemaps(
        string path,
        string[] names,
        int[] remaps,
        int tableOffset,
        string channel,
        int animatedCount,
        int staticCount)
    {
        for (int bone = 0; bone < remaps.Length; bone++)
        {
            int value = remaps[bone];
            if (value == AbsentRemap)
            {
                continue;
            }

            int at = tableOffset + 4 * bone;
            if (value < AbsentRemap)
            {
                throw Invalid(path, $"bone {bone} '{names[bone]}' {channel} remap {value} at offset {at} is below -1.");
            }

            if (value < StaticRemapBase)
            {
                if (value >= animatedCount)
                {
                    throw Invalid(path, $"bone {bone} '{names[bone]}' {channel} remap {value} at offset {at} selects animated {channel} track {value}, but the clip has {animatedCount} animated {channel} tracks.");
                }
            }
            else
            {
                int staticIndex = value - StaticRemapBase;
                if (staticIndex >= staticCount)
                {
                    throw Invalid(path, $"bone {bone} '{names[bone]}' {channel} remap {value} at offset {at} selects static {channel} index {staticIndex}, but the clip has {staticCount} static {channel} values.");
                }
            }
        }
    }

    /// <summary>Copies one raw int16 x, y, z, w rotation into <paramref name="destination"/>. Zero values are kept as stored.</summary>
    private static void ReadRawRotation(Cursor cursor, short[] destination, int offset)
    {
        destination[offset] = cursor.ReadInt16("rotation x");
        destination[offset + 1] = cursor.ReadInt16("rotation y");
        destination[offset + 2] = cursor.ReadInt16("rotation z");
        destination[offset + 3] = cursor.ReadInt16("rotation w");
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static InvalidDataException Invalid(string path, string detail)
    {
        return new InvalidDataException($"THREE KINGDOMS .anim '{path}': {detail}");
    }

    /// <summary>Sequential little-endian reader that reports the offset of every truncated or invalid field.</summary>
    private sealed class Cursor
    {
        private readonly byte[] _data;
        private readonly string _path;

        public Cursor(byte[] data, string path)
        {
            _data = data;
            _path = path;
        }

        public int Position { get; private set; }

        public int Remaining => _data.Length - Position;

        /// <summary>Throws when <paramref name="count"/> elements of <paramref name="elementSize"/> bytes do not fit in the remaining bytes.</summary>
        public void RequireElements(long count, long elementSize, string field)
        {
            if (elementSize == 0)
            {
                return;
            }

            if (count < 0 || count > Remaining / elementSize)
            {
                throw Invalid(_path, $"is truncated: {field} at offset {Position} needs {count} elements of {elementSize} bytes, but only {Remaining} bytes remain.");
            }
        }

        public uint ReadUInt32(string field)
        {
            RequireElements(1, 4, field);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return value;
        }

        public int ReadInt32(string field)
        {
            RequireElements(1, 4, field);
            int value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return value;
        }

        public short ReadInt16(string field)
        {
            RequireElements(1, 2, field);
            short value = BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(Position, 2));
            Position += 2;
            return value;
        }

        public float ReadSingle(string field)
        {
            RequireElements(1, 4, field);
            float value = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(Position, 4));
            Position += 4;
            return value;
        }

        public Vector3 ReadVector3(string field)
        {
            RequireElements(1, TranslationBytes, field);
            float x = ReadSingle(field);
            float y = ReadSingle(field);
            float z = ReadSingle(field);
            return new Vector3(x, y, z);
        }

        /// <summary>Reads a u16 length followed by printable ASCII bytes (0x20..0x7E).</summary>
        public string ReadAsciiString(string field)
        {
            int lengthOffset = Position;
            RequireElements(1, 2, field + " length");
            ushort length = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position, 2));
            Position += 2;
            RequireElements(length, 1, field);
            int start = Position;
            for (int index = 0; index < length; index++)
            {
                byte value = _data[start + index];
                if (value < 0x20 || value > 0x7E)
                {
                    throw Invalid(_path, $"{field} at offset {start + index} has non-printable byte 0x{value:X2}; names are ASCII (length field at offset {lengthOffset}).");
                }
            }

            Position += length;
            return Encoding.ASCII.GetString(_data, start, length);
        }
    }
}
