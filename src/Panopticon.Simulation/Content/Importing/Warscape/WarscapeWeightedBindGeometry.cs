#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>Where a bind normal came from. <see cref="Up"/> is the fallback when no influence has a usable normal.</summary>
internal enum WarscapeWeightedNormalSource
{
    Summed,
    HighestWeight,
    Up,
}

/// <summary>Source-space bind position and normal of one vertex.</summary>
internal readonly record struct WarscapeWeightedBindVertex(Vector3 Position, Vector3 Normal, WarscapeWeightedNormalSource NormalSource);

/// <summary>
/// Bind-pose geometry of a skinned vertex: the weighted sum of its influences in their bones' frame 0 world space.
/// Uses every source influence, before any reduction.
/// </summary>
internal static class WarscapeWeightedBindGeometry
{
    /// <summary>Lengths below this are treated as zero when a normal is summed.</summary>
    internal const float DegenerateLength = 1e-6f;

    public static WarscapeWeightedBindVertex Bind(IReadOnlyList<WarscapeWeightedInfluence> influences, IReadOnlyList<Matrix4x4> worlds)
    {
        ArgumentNullException.ThrowIfNull(influences);
        ArgumentNullException.ThrowIfNull(worlds);

        Vector3 position = Vector3.Zero;
        Vector3 normal = Vector3.Zero;
        WarscapeWeightedInfluence? highest = null;
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            Matrix4x4 world = worlds[(int)influence.Joint];
            position += influence.Weight * Vector3.Transform(influence.Position, world);
            normal += influence.Weight * Vector3.TransformNormal(influence.Normal, world);
            if (highest is null || influence.Weight > highest.Weight)
            {
                highest = influence;
            }
        }

        if (normal.Length() > DegenerateLength)
        {
            return new WarscapeWeightedBindVertex(position, normal, WarscapeWeightedNormalSource.Summed);
        }

        if (highest is not null)
        {
            Vector3 fallback = Vector3.TransformNormal(highest.Normal, worlds[(int)highest.Joint]);
            if (fallback.Length() > DegenerateLength)
            {
                return new WarscapeWeightedBindVertex(position, fallback, WarscapeWeightedNormalSource.HighestWeight);
            }
        }

        return new WarscapeWeightedBindVertex(position, Vector3.UnitY, WarscapeWeightedNormalSource.Up);
    }
}
