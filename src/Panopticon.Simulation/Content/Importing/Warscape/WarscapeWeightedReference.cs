#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// One reference skeleton for weighted meshes: its family name, the engine-space skeleton used for skinning, and the
/// source-space frame 0 world matrix of each bone (row-vector, quaternion as stored) used for the skeleton fit and for
/// bind geometry before the basis change.
/// </summary>
internal sealed record WarscapeWeightedReference(string Family, ImportedSkeleton Skeleton, IReadOnlyList<Matrix4x4> SourceWorlds)
{
    public int BoneCount => SourceWorlds.Count;
}
