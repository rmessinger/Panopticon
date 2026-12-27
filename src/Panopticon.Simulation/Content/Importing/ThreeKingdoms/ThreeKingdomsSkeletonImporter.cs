#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>
/// Converts THREE KINGDOMS .anim skeleton clips to C1 skeletons. Frame 0 is the bind pose. Source translations
/// map to engine space by (x, y, z) -> (z, -x, y); source quaternions map by (x, y, z, w) -> (-z, x, -y, w) and
/// are not inverted. Each inverse bind is the inverse of the frame 0 engine world matrix.
/// </summary>
internal static class ThreeKingdomsSkeletonImporter
{
    public const string SkeletonDirectory = "animations/skeletons/";

    private const string AnimExtension = ".anim";

    /// <summary>
    /// Virtual path of a skeleton clip. A bare name resolves under <see cref="SkeletonDirectory"/>; a name ending in
    /// .anim is used as the path.
    /// </summary>
    public static string SkeletonPath(string skeletonName)
    {
        ArgumentNullException.ThrowIfNull(skeletonName);
        string normalized = skeletonName.Replace('\\', '/').Trim();
        return normalized.EndsWith(AnimExtension, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : SkeletonDirectory + normalized + AnimExtension;
    }

    /// <summary>Imports a skeleton clip, or returns null when the clip file is absent.</summary>
    public static ImportedSkeleton? TryImport(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string path = SkeletonPath(name);
        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        using Stream stream = entry.Open();
        return CreateSkeleton(name, ThreeKingdomsAnimFile.Read(stream, path));
    }

    /// <summary>
    /// Skeleton from a clip's bone table with frame 0 as bind pose. Bones must be unique by name (case-insensitive)
    /// because the runtime binds by name. Parents precede children, as the reader guarantees.
    /// </summary>
    public static ImportedSkeleton CreateSkeleton(string name, ThreeKingdomsAnimFile clip)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.BoneCount == 0)
        {
            throw new InvalidDataException($"THREE KINGDOMS .anim '{clip.Path}' has no bones; a skeleton needs at least one bone.");
        }

        ValidateUniqueBoneNames(clip.Path, clip.BoneNames);
        var bones = new ImportedBone[clip.BoneCount];
        var worlds = new Matrix4x4[clip.BoneCount];
        for (int bone = 0; bone < bones.Length; bone++)
        {
            int parent = clip.ParentIndices[bone];
            (Vector3 translation, Quaternion rotation) = GetEnginePose(clip, 0, bone);
            Matrix4x4 local = ToLocalMatrix(translation, rotation);
            worlds[bone] = parent < 0 ? local : local * worlds[parent];
            if (!Matrix4x4.Invert(worlds[bone], out Matrix4x4 inverseBind))
            {
                throw new InvalidDataException(
                    $"THREE KINGDOMS .anim '{clip.Path}' bone {bone} '{clip.BoneNames[bone]}' has a singular frame 0 world transform.");
            }

            bones[bone] = new ImportedBone(
                clip.BoneNames[bone],
                parent,
                translation,
                rotation,
                inverseBind,
                bindScale: 1.0f,
                bindLocalMatrix: local);
        }

        return new ImportedSkeleton(name, bones);
    }

    /// <summary>
    /// Engine-space translation and rotation of one bone in one frame. Throws when the bone has no translation or
    /// rotation track, because a bind or pose needs both.
    /// </summary>
    internal static (Vector3 Translation, Quaternion Rotation) GetEnginePose(ThreeKingdomsAnimFile clip, int frame, int bone)
    {
        ArgumentNullException.ThrowIfNull(clip);
        string where = $"THREE KINGDOMS .anim '{clip.Path}': bone {bone} '{clip.BoneNames[bone]}' frame {frame}";
        if (!clip.TryGetTranslation(bone, frame, out Vector3 source))
        {
            throw new InvalidDataException($"{where} has no translation track.");
        }

        if (!clip.TryGetRotation(bone, frame, out Quaternion sourceRotation))
        {
            throw new InvalidDataException($"{where} has no rotation track.");
        }

        return (ToEngineTranslation(source), ToEngineRotation(sourceRotation));
    }

    /// <summary>Source-to-engine translation: (x, y, z) -> (z, -x, y).</summary>
    internal static Vector3 ToEngineTranslation(Vector3 source)
    {
        return new Vector3(source.Z, -source.X, source.Y);
    }

    /// <summary>
    /// Source-to-engine rotation for a measured xyzw Hamilton quaternion: (x, y, z, w) -> (-z, x, -y, w).
    /// The mapping is the basis conjugation of the rotation, so it is a rotation for the reflecting basis.
    /// </summary>
    internal static Quaternion ToEngineRotation(Quaternion source)
    {
        return Quaternion.Normalize(new Quaternion(-source.Z, source.X, -source.Y, source.W));
    }

    /// <summary>Row-vector local matrix: rotation, then translation.</summary>
    internal static Matrix4x4 ToLocalMatrix(Vector3 translation, Quaternion rotation)
    {
        return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>Throws when two bone names match ignoring case, naming both indices.</summary>
    internal static void ValidateUniqueBoneNames(string path, IReadOnlyList<string> names)
    {
        var firstIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int bone = 0; bone < names.Count; bone++)
        {
            if (firstIndexByName.TryGetValue(names[bone], out int first))
            {
                throw new InvalidDataException(
                    $"THREE KINGDOMS .anim '{path}': duplicate bone names: bones {first} '{names[first]}' and {bone} '{names[bone]}' " +
                    "match ignoring case; the runtime binds bones by name.");
            }

            firstIndexByName[names[bone]] = bone;
        }
    }
}
