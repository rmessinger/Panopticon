#nullable enable

using System;
using System.Collections.Generic;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Skeleton name to reference clip path. The clip's frame 0 supplies the bind pose for skinned VMPF
/// parts (deep dive section 4, "Reference clips"). Paths use forward slashes.
/// </summary>
internal static class Shogun2ReferencePoses
{
    private const string BattleMenClip = "animations/shogun_animation/battle/men/reference/shogun2_tpose.anim";

    private static readonly Dictionary<string, string> ClipsBySkeleton = new(StringComparer.Ordinal)
    {
        ["man_shogun"] = BattleMenClip,
        ["man"] = BattleMenClip,
        ["horse"] = "animations/shogun_animation/battle/animals/horse/reference/horse_base.anim",
        ["whale"] = "animations/shogun_animation/battle/animals/whale/reference/whale_ref_skel.anim",
        ["deer"] = "animations/shogun_animation/battle/animals/deer/reference/deer_ref_skel.anim",
        ["bear"] = "animations/shogun_animation/campaign/animals/bear/reference/bear_ref_skel.anim",
        ["bird"] = "animations/shogun_animation/battle/animals/birds/reference/birds_ref_skel.anim",
    };

    public static bool TryGet(string skeletonName, out string clipPath)
    {
        ArgumentNullException.ThrowIfNull(skeletonName);
        return ClipsBySkeleton.TryGetValue(skeletonName, out clipPath!);
    }
}
