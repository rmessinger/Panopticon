#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Loads the reference poses that weighted meshes are fitted against. Each pose is read once per <see cref="FileSystem"/>.
/// A reference file that is not in the packs is left out, which removes that candidate.
/// </summary>
internal static class WarscapeWeightedReferences
{
    private static readonly (string Family, string Path)[] Candidates =
    [
        ("human", "animations/reference/tpose.anim"),
        ("horse", "animations/horse/horse_base.anim"),
        ("camel", "animations/camel/camel_base.anim"),
        ("elephant", "animations/elephant/elephant_base.anim"),
    ];

    private static readonly ConditionalWeakTable<FileSystem, IReadOnlyList<WarscapeWeightedReference>> Cache = new();

    /// <summary>Reference skeletons in the order human, horse, camel, elephant, skipping any that are absent.</summary>
    public static IReadOnlyList<WarscapeWeightedReference> For(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return Cache.GetValue(fileSystem, Load);
    }

    private static IReadOnlyList<WarscapeWeightedReference> Load(FileSystem fileSystem)
    {
        var references = new List<WarscapeWeightedReference>(Candidates.Length);
        foreach ((string family, string path) in Candidates)
        {
            FileSystemEntry? entry = fileSystem.GetFile(path);
            if (entry is null)
            {
                continue;
            }

            AnimFile clip;
            using (Stream stream = entry.Open())
            {
                clip = AnimFile.Read(stream, path);
            }

            references.Add(new WarscapeWeightedReference(family, Shogun2SkeletonImporter.CreateSkeleton(family, clip), SourceWorlds(clip)));
        }

        return references;
    }

    /// <summary>
    /// Source-space frame 0 world matrices: local = CreateFromQuaternion(q) * CreateTranslation(t), with q as stored;
    /// world = local * parent world. Parents must precede children.
    /// </summary>
    internal static Matrix4x4[] SourceWorlds(AnimFile clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.FrameCount == 0)
        {
            throw new InvalidDataException($"ANIM '{clip.Path}' has no frames; frame 0 is the reference pose.");
        }

        var worlds = new Matrix4x4[clip.Bones.Count];
        for (int bone = 0; bone < worlds.Length; bone++)
        {
            int parent = clip.Bones[bone].ParentIndex;
            if (parent >= bone)
            {
                throw new InvalidDataException(
                    $"ANIM '{clip.Path}' bone {bone} '{clip.Bones[bone].Name}' has parent index {parent}; parents must precede children.");
            }

            AnimLocalPose pose = clip.GetLocalPose(0, bone);
            Matrix4x4 local = Matrix4x4.CreateFromQuaternion(pose.Rotation) * Matrix4x4.CreateTranslation(pose.Translation);
            worlds[bone] = parent < 0 ? local : local * worlds[parent];
        }

        return worlds;
    }
}
