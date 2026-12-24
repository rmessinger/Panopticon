using System;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Validates a BHA clip's preorder track tree against the bound BH3's
/// preorder bone tree before any indexed binding: every preorder position
/// must carry the same child count and both trees must have the same node
/// count. Child counts are compared across the shared indices first, so an
/// unequal-count pair reports its earliest real structural difference; a
/// fully identical shared prefix falls back to the first absent preorder
/// index. Identity is the preorder index; bone names repeat in the corpus
/// (delbowright occurs twice in horsearcher.BH3) and are never compared. A
/// mismatch throws the classified <see cref="TopologyMismatchReason"/>
/// failure with both total counts and that index, and the clip is not bound
/// (docs/roadmap/deep-dives/c14-rise-of-nations-models.md sections 2.5 and 7).
/// </summary>
internal static class RonTopologyValidator
{
    public const string TopologyMismatchReason = "topology_mismatch";

    /// <summary>
    /// Throws <see cref="BigHugeGamesMalformedException"/> (census outcome
    /// Failed) when the trees differ. The method returns no binding output,
    /// so a caller binds only after a validated match and a mismatch can
    /// never produce partial channels.
    /// </summary>
    public static void Validate(BhaFile animation, Bh3File model)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(model);

        int trackCount = animation.Tracks.Count;
        int boneCount = model.Bones.Count;

        // Shared indices first, so an unequal-count pair reports the earliest
        // real structural difference instead of stopping at the counts alone.
        int shared = Math.Min(trackCount, boneCount);
        for (int i = 0; i < shared; i++)
        {
            int trackChildren = animation.Tracks[i].ChildIndices.Count;
            int boneChildren = model.Bones[i].ChildIndices.Count;
            if (trackChildren != boneChildren)
            {
                throw new BigHugeGamesMalformedException(
                    TopologyMismatchReason,
                    $"BHA track {i} carries {trackChildren} child tracks but BH3 bone {i} carries {boneChildren} child bones at the first differing preorder index (track count {trackCount}, bone count {boneCount}); the clip is not bound.",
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
