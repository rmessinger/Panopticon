using System;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Validates a Legends BHA clip's preorder track tree against its source
/// BH3's preorder bone tree before any retargeting: equal node counts and an
/// equal preorder ParentIndex sequence, which also fixes the ordered child
/// structure. Identity is the preorder index; bone names repeat in the
/// corpus and no clip carries a bone name, so nothing else can match a track
/// to its bone. A mismatch throws the classified
/// <see cref="TopologyMismatchReason"/> failure with both total counts and
/// the first difference, and the clip is not bound.
/// </summary>
internal static class RiseOfLegendsTopologyValidator
{
    public const string TopologyMismatchReason = "topology_mismatch";

    /// <summary>
    /// Throws <see cref="BigHugeGamesMalformedException"/> (census outcome
    /// Failed) when the trees differ. The method returns no binding output,
    /// so a caller retargets only after a validated match and a mismatch can
    /// never produce partial channels.
    /// </summary>
    public static void Validate(BhaLegendsFile animation, Bh3LegendsFile sourceModel)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(sourceModel);

        int trackCount = animation.Tracks.Count;
        int boneCount = sourceModel.Bones.Count;

        // Shared indices first, so an unequal-count pair reports the earliest
        // real structural difference instead of stopping at the counts alone.
        // Preorder parents always precede their children, so every shared
        // index has a valid parent on both sides.
        int shared = Math.Min(trackCount, boneCount);
        for (int i = 0; i < shared; i++)
        {
            int trackParent = animation.Tracks[i].ParentIndex;
            int boneParent = sourceModel.Bones[i].ParentIndex;
            if (trackParent != boneParent)
            {
                throw new BigHugeGamesMalformedException(
                    TopologyMismatchReason,
                    $"BHA track {i} carries parent index {trackParent} but BH3 bone {i} carries parent index {boneParent} at the first differing preorder index (track count {trackCount}, bone count {boneCount}); the clip is not bound.",
                    animation.FilePath);
            }
        }

        if (trackCount != boneCount)
        {
            // The shared prefix is identical, so the first difference is the
            // first preorder position one tree does not reach.
            throw new BigHugeGamesMalformedException(
                TopologyMismatchReason,
                $"BHA track count {trackCount} differs from BH3 bone count {boneCount} at the first absent preorder index {shared}; the clip is not bound.",
                animation.FilePath);
        }
    }
}
