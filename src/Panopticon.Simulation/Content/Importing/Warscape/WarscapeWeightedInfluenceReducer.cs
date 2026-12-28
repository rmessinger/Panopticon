#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>Four bone slots of one vertex: joint indices and weights, unused slots at joint 0 with weight 0.</summary>
internal sealed record WarscapeWeightedSlots(uint[] Joints, float[] Weights, float DroppedWeight, bool RepeatsJoint);

/// <summary>
/// Reduces one vertex's source influences to four slots. Influences are validated, merged per joint in stored order,
/// zero weights dropped, and, when more than four joints remain, the four largest kept (ties by stored order) and
/// renormalised. <see cref="WarscapeWeightedSlots.DroppedWeight"/> is the sum of the weights removed before renormalising.
/// </summary>
internal static class WarscapeWeightedInfluenceReducer
{
    /// <summary>Bone slots per vertex in the runtime skinning layout.</summary>
    internal const int SlotCount = 4;

    public static WarscapeWeightedSlots Reduce(
        string path,
        string partName,
        int vertexIndex,
        IReadOnlyList<WarscapeWeightedInfluence> influences,
        int boneCount)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(partName);
        ArgumentNullException.ThrowIfNull(influences);

        var merged = new List<(uint Joint, float Weight)>(influences.Count);
        bool repeats = false;
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            if (influence.Joint >= boneCount)
            {
                throw new InvalidDataException(
                    $"WEIGHTED '{path}': part '{partName}' vertex {vertexIndex} influence joint {influence.Joint} " +
                    $"is outside the skeleton's {boneCount} bones.");
            }

            int existing = merged.FindIndex(entry => entry.Joint == influence.Joint);
            if (existing >= 0)
            {
                merged[existing] = (influence.Joint, merged[existing].Weight + influence.Weight);
                repeats = true;
            }
            else
            {
                merged.Add((influence.Joint, influence.Weight));
            }
        }

        var kept = merged.Where(entry => entry.Weight > 0).ToList();
        float dropped = 0;
        if (kept.Count > SlotCount)
        {
            var ranked = kept
                .Select((entry, order) => (entry.Joint, entry.Weight, Order: order))
                .OrderByDescending(entry => entry.Weight)
                .ThenBy(entry => entry.Order)
                .ToList();
            dropped = ranked.Skip(SlotCount).Sum(entry => entry.Weight);
            var top = ranked.Take(SlotCount).ToList();
            float total = top.Sum(entry => entry.Weight);
            kept = top.Select(entry => (entry.Joint, entry.Weight / total)).ToList();
        }

        var joints = new uint[SlotCount];
        var weights = new float[SlotCount];
        for (int slot = 0; slot < kept.Count; slot++)
        {
            joints[slot] = kept[slot].Joint;
            weights[slot] = kept[slot].Weight;
        }

        return new WarscapeWeightedSlots(joints, weights, dropped, repeats);
    }
}
