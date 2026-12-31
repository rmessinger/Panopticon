using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Poses imported sub-objects on a skeleton's bind to measure engine-space extents. Test-only.</summary>
internal static class WarscapeArtilleryPose
{
    /// <summary>World matrix of every bone at its bind local transform (row-vector, parents before children).</summary>
    public static Matrix4x4[] BoneWorlds(ImportedSkeleton skeleton)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (int bone = 0; bone < worlds.Length; bone++)
        {
            int parent = skeleton.Bones[bone].ParentIndex;
            worlds[bone] = parent < 0
                ? skeleton.Bones[bone].BindLocalMatrix
                : skeleton.Bones[bone].BindLocalMatrix * worlds[parent];
        }

        return worlds;
    }

    /// <summary>Extents of every sub-object's vertices after posing each on its parent bone.</summary>
    public static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<ImportedSubObject> subObjects, ImportedSkeleton skeleton)
    {
        Matrix4x4[] worlds = BoneWorlds(skeleton);
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Vector3 point in Posed(subObjects, worlds))
        {
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }

        return (min, max);
    }

    public static IEnumerable<Vector3> Posed(IEnumerable<ImportedSubObject> subObjects, Matrix4x4[] worlds)
    {
        foreach (ImportedSubObject subObject in subObjects)
        {
            var mesh = AsMesh(subObject);
            Matrix4x4 world = worlds[subObject.ParentBoneIndex];
            foreach (ImportedVertex vertex in mesh.Vertices)
            {
                yield return Vector3.Transform(vertex.Position, world);
            }
        }
    }

    private static ImportedMesh AsMesh(ImportedSubObject subObject)
    {
        return subObject.RenderObject as ImportedMesh
            ?? throw new InvalidOperationException($"'{subObject.FullName}' is not a mesh.");
    }

    /// <summary>The translation of one channel bone at a keyframe index, engine space.</summary>
    public static Vector3 Translation(ImportedAnimation animation, string bone, int keyframe)
    {
        var channels = animation.Channels.Where(channel => channel.Target.BoneName == bone).ToList();
        return new Vector3(
            channels.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationX).Keyframes[keyframe].FloatValue,
            channels.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationY).Keyframes[keyframe].FloatValue,
            channels.Single(channel => channel.ChannelType == ImportedAnimationChannelType.TranslationZ).Keyframes[keyframe].FloatValue);
    }
}
