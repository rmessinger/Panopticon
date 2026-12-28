#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Imports SHOGUN 2 version 1 and frame-rate-first <c>.anim</c> clips as <see cref="ImportedAnimation"/>. Channels
/// are offsets on the reference bind, not absolute transforms: per bone and frame, offset = local * inverse(bind),
/// so the runtime's AnimatedOffset * bind reproduces the clip's engine-space local transform. The bind is the
/// reference skeleton whose bone table matches the clip exactly; a clip that matches none binds to its own frame 0.
/// Each bone gets TranslationX, TranslationY, TranslationZ, and Quaternion channels that target the bone by its
/// canonical name. Asset names are pack paths with either slash. Format notes: deep dive section 5.
/// </summary>
internal sealed class Shogun2AnimationImporter : IAnimationImporter
{
    public const string FormatId = "ANIM";

    private const float ScaleTolerance = 1e-3f;

    // Men and the tpose share one clip, so "man" is not listed separately.
    private static readonly string[] ReferenceSkeletonNames = { "man_shogun", "horse", "whale", "deer", "bear", "bird" };

    private IReadOnlyList<ImportedSkeleton>? _references;

    public string Id => FormatId;

    /// <summary>
    /// Diagnostics of the most recent <see cref="ImportAnimation"/> call, cleared at its start. A note records a
    /// clip that matched no reference skeleton and therefore binds to its own frame 0.
    /// </summary>
    public Shogun2ImportDiagnostics Diagnostics { get; } = new();

    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(context);

        Diagnostics.Clear();
        if (name.Length == 0)
        {
            return null;
        }

        var clip = TryReadClip(name.Replace('\\', '/'), context);
        if (clip is null)
        {
            return null;
        }

        var bind = clip.Bones.Count == 0 ? null : ResolveBind(clip, context);
        return BuildAnimation(clip, bind, Diagnostics);
    }

    /// <summary>Reads a clip from the file system; null when the entry is missing. Throws for unreadable data.</summary>
    internal static AnimFile? TryReadClip(string clipPath, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(clipPath);
        ArgumentNullException.ThrowIfNull(context);

        var entry = context.FileSystem.GetFile(clipPath);
        if (entry is null)
        {
            return null;
        }

        // Pack entry streams are not seekable; buffer the clip so the reader can use spans.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return AnimFile.Read(buffered, clipPath);
    }

    /// <summary>
    /// Channels for every bone of the clip, one keyframe per stored frame at <c>frame / frameRate</c>. Each keyframe
    /// is the offset from <paramref name="bind"/> (bone b of the bind matches bone b of the clip). Rotations are
    /// normalized and flipped to the hemisphere of the previous keyframe, so interpolation takes the short arc.
    /// A clip with no bones yields an animation with no channels, and <paramref name="bind"/> may be null.
    /// </summary>
    internal static ImportedAnimation BuildAnimation(
        AnimFile clip,
        ImportedSkeleton? bind,
        Shogun2ImportDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(diagnostics);

        if (clip.FrameCount == 0)
        {
            throw new InvalidDataException($"ANIM '{clip.Path}' has no frames.");
        }

        if (!(clip.FrameRate > 0.0f) || !float.IsFinite(clip.FrameRate))
        {
            throw new InvalidDataException($"ANIM '{clip.Path}' has frame rate {clip.FrameRate}; it must be positive.");
        }

        if (!float.IsFinite(clip.DurationSeconds) || clip.DurationSeconds < 0.0f)
        {
            throw new InvalidDataException($"ANIM '{clip.Path}' has duration {clip.DurationSeconds}; it must be finite and non-negative.");
        }

        var animationName = GetAnimationName(clip.Path);
        var duration = TimeSpan.FromSeconds(clip.DurationSeconds);
        if (clip.Bones.Count == 0)
        {
            return new ImportedAnimation(animationName, duration, Array.Empty<ImportedAnimationChannel>());
        }

        if (bind is null || bind.Bones.Count != clip.Bones.Count)
        {
            throw new ArgumentException("The bind skeleton must have one bone per clip bone.", nameof(bind));
        }

        var names = Shogun2SkeletonImporter.CanonicalBoneNamesOf(clip);
        var channels = new List<ImportedAnimationChannel>(clip.Bones.Count * 4);
        var largestScaleDeviation = 0.0f;
        for (var b = 0; b < clip.Bones.Count; b++)
        {
            if (!Matrix4x4.Invert(bind.Bones[b].BindLocalMatrix, out var inverseBind))
            {
                throw new InvalidDataException(
                    $"ANIM '{clip.Path}' bone {b} '{names[b]}': its bind transform is singular.");
            }

            var translationX = new ImportedKeyframe[clip.FrameCount];
            var translationY = new ImportedKeyframe[clip.FrameCount];
            var translationZ = new ImportedKeyframe[clip.FrameCount];
            var rotations = new ImportedKeyframe[clip.FrameCount];
            Quaternion? previous = null;
            for (var f = 0; f < clip.FrameCount; f++)
            {
                var pose = Shogun2SkeletonImporter.GetEnginePose(clip, f, b);
                var offset = Shogun2SkeletonImporter.ToLocalMatrix(pose) * inverseBind;
                largestScaleDeviation = Math.Max(largestScaleDeviation, ScaleDeviation(offset));

                var rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(offset));
                if (previous is { } last && Quaternion.Dot(last, rotation) < 0.0f)
                {
                    rotation = -rotation;
                }

                previous = rotation;
                var translation = new Vector3(offset.M41, offset.M42, offset.M43);
                var time = TimeSpan.FromSeconds(f / (double)clip.FrameRate);
                translationX[f] = ImportedKeyframe.FromFloat(time, translation.X);
                translationY[f] = ImportedKeyframe.FromFloat(time, translation.Y);
                translationZ[f] = ImportedKeyframe.FromFloat(time, translation.Z);
                rotations[f] = ImportedKeyframe.FromQuaternion(time, rotation);
            }

            var target = ImportedAnimationTarget.CreateBoneName(names[b]);
            channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationX, translationX));
            channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationY, translationY));
            channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.TranslationZ, translationZ));
            channels.Add(new ImportedAnimationChannel(target, ImportedAnimationChannelType.Quaternion, rotations));
        }

        if (largestScaleDeviation > ScaleTolerance)
        {
            diagnostics.Warn(
                $"ANIM '{clip.Path}': offsets carry non-unit scale up to {largestScaleDeviation:G3} (tolerance {ScaleTolerance:G3}).");
        }

        return new ImportedAnimation(animationName, duration, channels);
    }

    /// <summary>
    /// The reference skeleton whose bone table (canonical names and parent indices) equals the clip's, or the clip's
    /// own frame 0 skeleton when none does. Reference skeletons are read once per importer instance.
    /// </summary>
    private ImportedSkeleton ResolveBind(AnimFile clip, AssetImportContext context)
    {
        var names = Shogun2SkeletonImporter.CanonicalBoneNamesOf(clip);
        foreach (var reference in GetReferences(context))
        {
            if (HasSameBoneTable(reference, clip, names))
            {
                return reference;
            }
        }

        Diagnostics.Info(
            $"ANIM '{clip.Path}': no reference skeleton has this bone table; bind is the clip's frame 0.");
        return Shogun2SkeletonImporter.CreateSkeleton(clip.Path, clip);
    }

    private IReadOnlyList<ImportedSkeleton> GetReferences(AssetImportContext context)
    {
        if (_references is not null)
        {
            return _references;
        }

        var references = new List<ImportedSkeleton>();
        foreach (var skeletonName in ReferenceSkeletonNames)
        {
            if (!Shogun2ReferencePoses.TryGet(skeletonName, out var clipPath))
            {
                continue;
            }

            var clip = TryReadClip(clipPath, context);
            if (clip is null || clip.Bones.Count == 0)
            {
                continue;
            }

            references.Add(Shogun2SkeletonImporter.CreateSkeleton(clipPath, clip));
        }

        _references = references;
        return references;
    }

    internal static bool HasSameBoneTable(ImportedSkeleton reference, AnimFile clip, IReadOnlyList<string> names)
    {
        if (reference.Bones.Count != clip.Bones.Count)
        {
            return false;
        }

        for (var b = 0; b < names.Count; b++)
        {
            if (reference.Bones[b].Name != names[b] || reference.Bones[b].ParentIndex != clip.Bones[b].ParentIndex)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Largest deviation from unit length among the rows of the rotation part.</summary>
    private static float ScaleDeviation(Matrix4x4 matrix)
    {
        var r0 = new Vector3(matrix.M11, matrix.M12, matrix.M13).Length();
        var r1 = new Vector3(matrix.M21, matrix.M22, matrix.M23).Length();
        var r2 = new Vector3(matrix.M31, matrix.M32, matrix.M33).Length();
        return MathF.Max(MathF.Abs(r0 - 1.0f), MathF.Max(MathF.Abs(r1 - 1.0f), MathF.Abs(r2 - 1.0f)));
    }

    private static string GetAnimationName(string clipPath)
    {
        var file = clipPath;
        var lastSeparator = file.LastIndexOfAny(new[] { '/', '\\' });
        if (lastSeparator >= 0)
        {
            file = file[(lastSeparator + 1)..];
        }

        var extension = file.LastIndexOf('.');
        return extension > 0 ? file[..extension] : file;
    }
}
