using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Pure skinning functions for the EMPIRE weighted-mesh comparison, in model space (metres). The elephant proof and the
/// installed skinning test both call these, so they measure the same thing.
/// <list type="bullet">
/// <item><see cref="Full"/>: every stored influence at its engine position through the posed world (the truth).</item>
/// <item><see cref="Current"/>: the importer's four bone slots through the skin matrices, at the importer bind position.</item>
/// <item><see cref="SingleBind"/>: every merged joint applied to one shared bind position.</item>
/// <item><see cref="Four"/>: only the joints the importer's reducer keeps, each influence at its own position, weights renormalised.</item>
/// </list>
/// </summary>
internal static class WarscapeSkinningComparison
{
    /// <summary>Bone world matrices per frame: world = R(q) T(t) BindLocal * parent world. A missing channel is identity or zero.</summary>
    public static Matrix4x4[][] World(ImportedAnimation anim, IReadOnlyList<ImportedBone> bones)
    {
        var lookup = new Dictionary<(string, ImportedAnimationChannelType), ImportedAnimationChannel>();
        foreach (ImportedAnimationChannel channel in anim.Channels)
        {
            lookup[(channel.Target.BoneName, channel.ChannelType)] = channel;
        }

        int frames = anim.Channels.Count == 0 ? 1 : anim.Channels.Max(channel => channel.Keyframes.Count);
        var world = new Matrix4x4[frames][];
        for (int f = 0; f < frames; f++)
        {
            world[f] = new Matrix4x4[bones.Count];
            for (int b = 0; b < bones.Count; b++)
            {
                ImportedBone bone = bones[b];
                Matrix4x4 local = bone.BindLocalMatrix;
                if (lookup.ContainsKey((bone.Name, ImportedAnimationChannelType.TranslationX))
                    || lookup.ContainsKey((bone.Name, ImportedAnimationChannelType.Quaternion)))
                {
                    var translation = new Vector3(
                        Float(lookup, bone.Name, ImportedAnimationChannelType.TranslationX, f),
                        Float(lookup, bone.Name, ImportedAnimationChannelType.TranslationY, f),
                        Float(lookup, bone.Name, ImportedAnimationChannelType.TranslationZ, f));
                    Quaternion rotation = lookup.TryGetValue((bone.Name, ImportedAnimationChannelType.Quaternion), out ImportedAnimationChannel? quaternion)
                        ? Key(quaternion, f).QuaternionValue
                        : Quaternion.Identity;
                    local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation) * bone.BindLocalMatrix;
                }

                world[f][b] = bone.ParentIndex < 0 ? local : local * world[f][bone.ParentIndex];
            }
        }

        return world;
    }

    /// <summary>Skin matrices of one frame: InverseBind * world.</summary>
    public static Matrix4x4[] Skin(Matrix4x4[] world, IReadOnlyList<ImportedBone> bones)
    {
        return Enumerable.Range(0, bones.Count).Select(b => bones[b].InverseBindMatrix * world[b]).ToArray();
    }

    /// <summary>Distance in millimetres between two model-space positions in metres.</summary>
    public static double Mm(Vector3 a, Vector3 b)
    {
        return Vector3.Distance(a, b) * 1000.0;
    }

    /// <summary>Joints with positive total weight, merged per joint, in order of first appearance.</summary>
    public static List<(uint Joint, float Weight)> MergedJoints(IReadOnlyList<WarscapeWeightedInfluence> influences)
    {
        var order = new List<uint>();
        var totals = new Dictionary<uint, float>();
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            if (!totals.ContainsKey(influence.Joint))
            {
                order.Add(influence.Joint);
                totals[influence.Joint] = 0f;
            }

            totals[influence.Joint] += influence.Weight;
        }

        return order.Where(joint => totals[joint] > 0f).Select(joint => (joint, totals[joint])).ToList();
    }

    /// <summary>Joints the importer's reducer keeps for one vertex: the slots with a positive weight.</summary>
    public static HashSet<uint> KeptJoints(
        string path,
        string partName,
        int vertexIndex,
        IReadOnlyList<WarscapeWeightedInfluence> influences,
        int boneCount)
    {
        WarscapeWeightedSlots slots = WarscapeWeightedInfluenceReducer.Reduce(path, partName, vertexIndex, influences, boneCount);
        var kept = new HashSet<uint>();
        for (int k = 0; k < slots.Joints.Length; k++)
        {
            if (slots.Weights[k] > 0f)
            {
                kept.Add(slots.Joints[k]);
            }
        }

        return kept;
    }

    /// <summary>Truth: every stored influence at its engine position (<see cref="Shogun2AxisSystem.ToEnginePosition"/>) through the posed world.</summary>
    public static Vector3 Full(IReadOnlyList<WarscapeWeightedInfluence> influences, Matrix4x4[] world)
    {
        var sum = Vector3.Zero;
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            sum += influence.Weight * Vector3.Transform(Shogun2AxisSystem.ToEnginePosition(influence.Position), world[(int)influence.Joint]);
        }

        return sum;
    }

    /// <summary>The importer's four bone slots through the skin matrices, at the importer's bind position.</summary>
    public static Vector3 Current(ImportedVertex vertex, Matrix4x4[] skin)
    {
        return Vector3.Transform(vertex.Position, skin[vertex.BoneIndex0]) * vertex.BoneWeight0
            + Vector3.Transform(vertex.Position, skin[vertex.BoneIndex1]) * vertex.BoneWeight1
            + Vector3.Transform(vertex.Position, skin[vertex.BoneIndex2]) * vertex.BoneWeight2
            + Vector3.Transform(vertex.Position, skin[vertex.BoneIndex3]) * vertex.BoneWeight3;
    }

    /// <summary>Every merged joint applied to one shared bind position: the single-bind-position error source.</summary>
    public static Vector3 SingleBind(IReadOnlyList<WarscapeWeightedInfluence> influences, Vector3 bind, Matrix4x4[] skin)
    {
        var sum = Vector3.Zero;
        foreach ((uint joint, float weight) in MergedJoints(influences))
        {
            sum += weight * Vector3.Transform(bind, skin[(int)joint]);
        }

        return sum;
    }

    /// <summary>
    /// Only the kept joints, each influence at its own engine position through the posed world, with the kept weights
    /// renormalised to sum to one.
    /// </summary>
    public static Vector3 Four(IReadOnlyList<WarscapeWeightedInfluence> influences, Matrix4x4[] world, ISet<uint> kept)
    {
        float total = 0f;
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            if (kept.Contains(influence.Joint))
            {
                total += influence.Weight;
            }
        }

        var sum = Vector3.Zero;
        if (total <= 0f)
        {
            return sum;
        }

        foreach (WarscapeWeightedInfluence influence in influences)
        {
            if (kept.Contains(influence.Joint))
            {
                sum += (influence.Weight / total) * Vector3.Transform(Shogun2AxisSystem.ToEnginePosition(influence.Position), world[(int)influence.Joint]);
            }
        }

        return sum;
    }

    /// <summary>The 99th percentile of sorted values: entry (long)(n * 0.99). Exact, with no interpolation.</summary>
    public static double Percentile99(double[] sorted)
    {
        return sorted[(long)(sorted.Length * 0.99)];
    }

    private static float Float(Dictionary<(string, ImportedAnimationChannelType), ImportedAnimationChannel> lookup, string bone, ImportedAnimationChannelType type, int frame)
    {
        return lookup.TryGetValue((bone, type), out ImportedAnimationChannel? channel) ? Key(channel, frame).FloatValue : 0f;
    }

    private static ImportedKeyframe Key(ImportedAnimationChannel channel, int frame)
    {
        return channel.Keyframes[Math.Min(frame, channel.Keyframes.Count - 1)];
    }
}
