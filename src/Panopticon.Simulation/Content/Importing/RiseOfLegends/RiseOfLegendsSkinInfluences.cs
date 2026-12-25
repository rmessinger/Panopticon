#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// The one skin-influence computation over a parsed BH3: the distinct positive-weight bones of
/// every render vertex, aggregated onto their owning bones the way the model importer blends.
/// Both importers use it: the model importer to blend a model up to
/// <see cref="MaximumBoneInfluences"/> or import it static only above that, and the animation
/// importer to refuse a static-only target before any clip work.
/// </summary>
internal static class RiseOfLegendsSkinInfluences
{
    /// <summary>Maximum distinct positive-weight bones that blend into one animated vertex.</summary>
    internal const int MaximumBoneInfluences = 4;

    /// <summary>
    /// One entry per render vertex: bone index to summed positive weight, or null when the render
    /// vertex carries no positive weight (a malformed model the model importer refuses
    /// separately).
    /// </summary>
    internal static Dictionary<uint, float>?[] Compute(Bh3LegendsFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var mesh = file.Mesh;
        var boneOfEntry = new int[mesh.SkinEntryCount];
        foreach (var bone in file.Bones)
        {
            for (var i = bone.VertexStart; i < bone.VertexStart + bone.VertexCount; i++)
            {
                boneOfEntry[i] = bone.Index;
            }
        }

        var references = mesh.SkinVertexReferences.Span;
        var weights = mesh.SkinWeights.Span;
        var influences = new Dictionary<uint, float>?[mesh.RenderVertexCount];
        for (var entry = 0; entry < mesh.SkinEntryCount; entry++)
        {
            var weight = weights[entry];
            if (weight <= 0f)
            {
                continue;
            }

            var renderVertex = (int)references[entry];
            var bone = (uint)boneOfEntry[entry];
            if (influences[renderVertex] is { } aggregate)
            {
                aggregate[bone] = aggregate.GetValueOrDefault(bone) + weight;
            }
            else
            {
                influences[renderVertex] = new Dictionary<uint, float> { [bone] = weight };
            }
        }

        return influences;
    }

    /// <summary>
    /// The largest distinct-bone count over all render vertices; 0 when none carry positive
    /// weights. Render vertices with no positive weight are ignored here: they are a malformed
    /// model the model importer refuses, not a blend limit question.
    /// </summary>
    internal static int MaximumDistinctBones(Bh3LegendsFile file)
    {
        var maximum = 0;
        foreach (var aggregate in Compute(file))
        {
            if (aggregate is { } influences && influences.Count > maximum)
            {
                maximum = influences.Count;
            }
        }

        return maximum;
    }
}
