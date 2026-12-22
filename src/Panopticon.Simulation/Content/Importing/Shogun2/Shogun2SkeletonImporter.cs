#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Skeleton and engine-space pose of a SHOGUN 2 clip, shared by the animation importer and the RMV2 skeleton
/// import. Bone names are canonicalized so the reference clip and the animated clips bind by exact name.
/// Local transforms convert by conjugation with the source-to-engine basis, which keeps every bone's engine
/// world position equal to <see cref="Shogun2AxisSystem.ToEnginePosition"/> of its source world position.
/// Animation channels are offsets on the reference bind, not absolute transforms: the importer owns that rule.
/// </summary>
internal static class Shogun2SkeletonImporter
{
    /// <summary>Named gap: two bones canonicalize to the same name, so channels cannot bind by name.</summary>
    public const string DuplicateBoneNamesReason = "duplicate bone names after canonicalization";

    /// <summary>Named gap: a stored bone translation is NaN or infinite.</summary>
    public const string NonFiniteTranslationReason = "non-finite translation";

    /// <summary>Named gap: a stored rotation is NaN, infinite, or zero.</summary>
    public const string NonFiniteRotationReason = "non-finite or zero rotation";

    /// <summary>Named gap: the clip has no bones, so it has no skeleton.</summary>
    public const string NoBonesReason = "no bones";

    // The reference clip spells these roll bones differently from the 3,703 men clips (deep dive section 5).
    private static readonly Dictionary<string, string> CanonicalBoneNames = new(StringComparer.Ordinal)
    {
        ["LeftForearmRoll"] = "LeftForeArmRoll",
        ["RightForearmRoll"] = "RightForeArmRoll",
    };

    // Row-vector matrix with engine = source * SourceToEngine, equal to Shogun2AxisSystem's (x, y, z) -> (z, -x, y).
    private static readonly Matrix4x4 SourceToEngine = new(
        0.0f, -1.0f, 0.0f, 0.0f,
        0.0f, 0.0f, 1.0f, 0.0f,
        1.0f, 0.0f, 0.0f, 0.0f,
        0.0f, 0.0f, 0.0f, 1.0f);

    private static readonly Matrix4x4 EngineToSource = Matrix4x4.Transpose(SourceToEngine);

    public static string CanonicalizeBoneName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return CanonicalBoneNames.TryGetValue(name, out var canonical) ? canonical : name;
    }

    /// <summary>
    /// Canonical names of a clip's bones, in table order. Throws <see cref="DuplicateBoneNamesReason"/> when two
    /// bones collide (ignoring case), because the runtime binds channels by name.
    /// </summary>
    public static IReadOnlyList<string> CanonicalBoneNamesOf(AnimFile clip)
    {
        ArgumentNullException.ThrowIfNull(clip);

        var names = new string[clip.Bones.Count];
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var b = 0; b < names.Length; b++)
        {
            var name = CanonicalizeBoneName(clip.Bones[b].Name);
            if (name.Length == 0)
            {
                throw new InvalidDataException($"ANIM '{clip.Path}': bone {b} has an empty name.");
            }

            if (indexByName.TryGetValue(name, out var first))
            {
                throw new InvalidDataException(
                    $"ANIM '{clip.Path}': {DuplicateBoneNamesReason}: bones {first} and {b} both canonicalize to '{name}'.");
            }

            indexByName[name] = b;
            names[b] = name;
        }

        return names;
    }

    /// <summary>
    /// Engine-space local transform of one bone in one frame. The stored quaternion is normalized, then its
    /// local matrix (rotation, then translation, row-vector) is conjugated by the basis: L' = B^-1 L B.
    /// </summary>
    public static AnimLocalPose GetEnginePose(AnimFile clip, int frameIndex, int boneIndex)
    {
        ArgumentNullException.ThrowIfNull(clip);

        var source = clip.GetLocalPose(frameIndex, boneIndex);
        var where = $"ANIM '{clip.Path}': frame {frameIndex} bone {boneIndex} '{clip.Bones[boneIndex].Name}'";
        if (!IsFinite(source.Translation))
        {
            throw new InvalidDataException(
                $"{where}: {NonFiniteTranslationReason}: translation {source.Translation}.");
        }

        if (!IsFinite(source.Rotation) || source.Rotation.LengthSquared() == 0.0f)
        {
            throw new InvalidDataException(
                $"{where}: {NonFiniteRotationReason}: rotation {source.Rotation}.");
        }

        var rotation = Quaternion.Normalize(source.Rotation);
        var sourceLocal = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(source.Translation);
        var engineLocal = EngineToSource * sourceLocal * SourceToEngine;
        return new AnimLocalPose(
            new Vector3(engineLocal.M41, engineLocal.M42, engineLocal.M43),
            Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(engineLocal)));
    }

    /// <summary>Row-vector local matrix of a pose: rotation, then translation.</summary>
    public static Matrix4x4 ToLocalMatrix(AnimLocalPose pose)
    {
        return Matrix4x4.CreateFromQuaternion(pose.Rotation) * Matrix4x4.CreateTranslation(pose.Translation);
    }

    /// <summary>
    /// Skeleton from a clip's bone table with its frame 0 pose as bind. Bones must list parents before children.
    /// The inverse bind is the inverse of the engine-space frame 0 world matrix, so skinning is identity at bind.
    /// </summary>
    public static ImportedSkeleton CreateSkeleton(string name, AnimFile clip)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(clip);

        if (clip.Bones.Count == 0)
        {
            throw new InvalidDataException($"ANIM '{clip.Path}': {NoBonesReason}; a skeleton needs at least one bone.");
        }

        if (clip.FrameCount == 0)
        {
            throw new InvalidDataException($"ANIM '{clip.Path}' has no frames; frame 0 is the bind pose.");
        }

        var names = CanonicalBoneNamesOf(clip);
        var bones = new ImportedBone[clip.Bones.Count];
        var worlds = new Matrix4x4[clip.Bones.Count];
        for (var b = 0; b < bones.Length; b++)
        {
            var parent = clip.Bones[b].ParentIndex;
            if (parent >= b)
            {
                throw new InvalidDataException(
                    $"ANIM '{clip.Path}' bone {b} '{clip.Bones[b].Name}' has parent index {parent}; " +
                    "parents must precede children.");
            }

            var pose = GetEnginePose(clip, 0, b);
            var local = ToLocalMatrix(pose);
            worlds[b] = parent < 0 ? local : local * worlds[parent];
            if (!Matrix4x4.Invert(worlds[b], out var inverseBind))
            {
                throw new InvalidDataException(
                    $"ANIM '{clip.Path}' bone {b} '{clip.Bones[b].Name}' has a singular frame 0 world transform.");
            }

            bones[b] = new ImportedBone(
                names[b],
                parent,
                pose.Translation,
                pose.Rotation,
                inverseBind,
                bindScale: 1.0f,
                bindLocalMatrix: local);
        }

        return new ImportedSkeleton(name, bones);
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static bool IsFinite(Quaternion value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
    }
}
