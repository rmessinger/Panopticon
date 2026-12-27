#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>
/// Imports THREE KINGDOMS version 7 <c>.anim</c> clips as <see cref="ImportedAnimation"/>. Channels are offsets on the
/// reference bind, as in the SHOGUN 2 importer: per bone and frame, offset = clipLocal * inverse(bind.BindLocalMatrix),
/// so the runtime's AnimatedOffset * bind reproduces the clip's engine-space local transform. The reference skeleton is
/// the asset at <see cref="ThreeKingdomsSkeletonImporter.SkeletonPath"/> named by the clip header; its bone table (count,
/// names, parents) must equal the clip's exactly. Frame 0 of the skeleton is its bind; the clip's own frame 0 is never
/// used as a bind. Each bone targets its exact name.
/// </summary>
/// <remarks>
/// A bone's translation and rotation tracks are independent: the offset translation depends only on the clip
/// translation and the bind, and the offset rotation only on the clip rotation and the bind rotation. An absent
/// component is substituted from the bind when computing the offset, which makes that offset component zero or identity;
/// no channel is emitted for an absent track. Static tracks emit one key at time zero; animated tracks emit one key per
/// frame at <c>frame / framesPerSecond</c>. Scale channels are not emitted.
/// </remarks>
internal sealed class ThreeKingdomsAnimationImporter : IAnimationImporter
{
    public const string FormatId = "ANIM_3K";

    private const string AnimExtension = ".anim";

    public string Id => FormatId;

    /// <summary>
    /// Imports a clip by virtual path. Returns null for a blank name, a name that does not end in .anim, or a missing
    /// file. Malformed clips, missing or mismatched reference skeletons, and invalid referenced data throw
    /// <see cref="InvalidDataException"/> with the clip path.
    /// </summary>
    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string path = name.Replace('\\', '/');
        if (!path.EndsWith(AnimExtension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        ThreeKingdomsAnimFile clip;
        using (Stream stream = entry.Open())
        {
            clip = ThreeKingdomsAnimFile.Read(stream, path);
        }

        return BuildAnimation(clip, context);
    }

    private static ImportedAnimation BuildAnimation(ThreeKingdomsAnimFile clip, AssetImportContext context)
    {
        string animationName = GetAnimationName(clip.Path);
        var duration = TimeSpan.FromSeconds(clip.DurationSeconds);
        if (clip.BoneCount == 0)
        {
            return new ImportedAnimation(animationName, duration, Array.Empty<ImportedAnimationChannel>());
        }

        ImportedSkeleton reference = LoadReferenceSkeleton(clip, context);
        Dictionary<string, int> referenceIndexByName = ValidateBoneTable(clip, reference);

        var channels = new List<ImportedAnimationChannel>(clip.BoneCount * 4);
        for (int bone = 0; bone < clip.BoneCount; bone++)
        {
            bool hasTranslation = clip.TranslationRemaps[bone] != ThreeKingdomsAnimFile.AbsentRemap;
            bool hasRotation = clip.RotationRemaps[bone] != ThreeKingdomsAnimFile.AbsentRemap;
            if (!hasTranslation && !hasRotation)
            {
                continue;
            }

            string boneName = clip.BoneNames[bone];
            ImportedBone bind = reference.Bones[referenceIndexByName[boneName]];
            ComputeOffsets(clip, bone, bind, out Vector3[] translations, out Quaternion[] rotations);
            var target = ImportedAnimationTarget.CreateBoneName(boneName);

            if (hasTranslation)
            {
                bool isStatic = clip.TranslationRemaps[bone] >= ThreeKingdomsAnimFile.StaticRemapBase;
                int keyCount = isStatic ? 1 : clip.FrameCount;
                var x = new ImportedKeyframe[keyCount];
                var y = new ImportedKeyframe[keyCount];
                var z = new ImportedKeyframe[keyCount];
                for (int key = 0; key < keyCount; key++)
                {
                    TimeSpan time = KeyTime(clip, key, isStatic);
                    x[key] = ImportedKeyframe.FromFloat(time, translations[key].X);
                    y[key] = ImportedKeyframe.FromFloat(time, translations[key].Y);
                    z[key] = ImportedKeyframe.FromFloat(time, translations[key].Z);
                }

                channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationX, x));
                channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationY, y));
                channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationZ, z));
            }

            if (hasRotation)
            {
                bool isStatic = clip.RotationRemaps[bone] >= ThreeKingdomsAnimFile.StaticRemapBase;
                int keyCount = isStatic ? 1 : clip.FrameCount;
                var keys = new ImportedKeyframe[keyCount];
                for (int key = 0; key < keyCount; key++)
                {
                    keys[key] = ImportedKeyframe.FromQuaternion(KeyTime(clip, key, isStatic), rotations[key]);
                }

                channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.Quaternion, keys));
            }
        }

        return new ImportedAnimation(animationName, duration, channels);
    }

    /// <summary>
    /// Per-frame bind-relative offsets for one bone. Each frame's clip local is built from the engine pose, with an
    /// absent component taken from the bind, then multiplied by the inverse bind. Rotations are flipped into the
    /// hemisphere of the previous frame so interpolation takes the short arc.
    /// </summary>
    private static void ComputeOffsets(
        ThreeKingdomsAnimFile clip,
        int bone,
        ImportedBone bind,
        out Vector3[] translations,
        out Quaternion[] rotations)
    {
        if (!Matrix4x4.Invert(bind.BindLocalMatrix, out Matrix4x4 inverseBind))
        {
            throw new InvalidDataException(
                $"THREE KINGDOMS .anim '{clip.Path}' bone {bone} '{clip.BoneNames[bone]}': its reference bind transform is singular.");
        }

        translations = new Vector3[clip.FrameCount];
        rotations = new Quaternion[clip.FrameCount];
        Quaternion? previous = null;
        for (int frame = 0; frame < clip.FrameCount; frame++)
        {
            Vector3 translation = clip.TryGetTranslation(bone, frame, out Vector3 sourceTranslation)
                ? ThreeKingdomsSkeletonImporter.ToEngineTranslation(sourceTranslation)
                : bind.BindTranslation;
            Quaternion rotation = clip.TryGetRotation(bone, frame, out Quaternion sourceRotation)
                ? ThreeKingdomsSkeletonImporter.ToEngineRotation(sourceRotation)
                : bind.BindRotation;

            Matrix4x4 offset = ThreeKingdomsSkeletonImporter.ToLocalMatrix(translation, rotation) * inverseBind;
            translations[frame] = new Vector3(offset.M41, offset.M42, offset.M43);

            Quaternion normalized = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(offset));
            if (previous is { } last && Quaternion.Dot(last, normalized) < 0.0f)
            {
                normalized = -normalized;
            }

            rotations[frame] = normalized;
            previous = normalized;
        }
    }

    /// <summary>Static tracks hold one key at time zero; animated tracks use <c>frame / framesPerSecond</c>.</summary>
    private static TimeSpan KeyTime(ThreeKingdomsAnimFile clip, int key, bool isStatic)
    {
        return isStatic ? TimeSpan.Zero : TimeSpan.FromSeconds(key / (double)clip.FramesPerSecond);
    }

    /// <summary>Reads the skeleton named by the clip header. A missing skeleton throws; the clip's frame 0 is never used.</summary>
    private static ImportedSkeleton LoadReferenceSkeleton(ThreeKingdomsAnimFile clip, AssetImportContext context)
    {
        string skeletonName = clip.SkeletonName;
        string skeletonPath = ThreeKingdomsSkeletonImporter.SkeletonPath(skeletonName);
        ImportedSkeleton? skeleton = string.IsNullOrWhiteSpace(skeletonName)
            ? null
            : ThreeKingdomsSkeletonImporter.TryImport(skeletonName, context);
        return skeleton ?? throw new InvalidDataException(
            $"THREE KINGDOMS .anim '{clip.Path}' names skeleton '{skeletonName}', but its reference skeleton is missing at '{skeletonPath}'.");
    }

    /// <summary>
    /// Requires the clip's bone table to equal the reference skeleton's: same count, and the same name and parent at every
    /// index. Returns the reference index of each bone name, for exact-name binding.
    /// </summary>
    private static Dictionary<string, int> ValidateBoneTable(ThreeKingdomsAnimFile clip, ImportedSkeleton skeleton)
    {
        string skeletonPath = ThreeKingdomsSkeletonImporter.SkeletonPath(clip.SkeletonName);
        if (skeleton.Bones.Count != clip.BoneCount)
        {
            throw Mismatch(
                clip,
                skeletonPath,
                $"bone count is {clip.BoneCount} in the clip and {skeleton.Bones.Count} in the skeleton");
        }

        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int bone = 0; bone < clip.BoneCount; bone++)
        {
            ImportedBone reference = skeleton.Bones[bone];
            string clipName = clip.BoneNames[bone];
            if (!string.Equals(reference.Name, clipName, StringComparison.Ordinal))
            {
                throw Mismatch(
                    clip,
                    skeletonPath,
                    $"bone {bone} is '{clipName}' in the clip and '{reference.Name}' in the skeleton");
            }

            if (reference.ParentIndex != clip.ParentIndices[bone])
            {
                throw Mismatch(
                    clip,
                    skeletonPath,
                    $"bone {bone} '{clipName}' has parent {clip.ParentIndices[bone]} in the clip and {reference.ParentIndex} in the skeleton");
            }

            indexByName[clipName] = bone;
        }

        return indexByName;
    }

    private static InvalidDataException Mismatch(ThreeKingdomsAnimFile clip, string skeletonPath, string mismatch)
    {
        return new InvalidDataException(
            $"THREE KINGDOMS .anim '{clip.Path}' does not match its reference skeleton '{clip.SkeletonName}' at '{skeletonPath}': first mismatch: {mismatch}.");
    }

    private static string GetAnimationName(string clipPath)
    {
        int separator = clipPath.LastIndexOf('/');
        string file = separator >= 0 ? clipPath[(separator + 1)..] : clipPath;
        int dot = file.LastIndexOf('.');
        return dot > 0 ? file[..dot] : file;
    }
}
