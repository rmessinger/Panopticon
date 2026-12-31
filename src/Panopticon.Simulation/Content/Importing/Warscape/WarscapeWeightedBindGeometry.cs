#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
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

    /// <summary>
    /// Engine-space bind direction of a stored tangent or binormal. The stored vector is one local-space vector that every
    /// influence transforms with its own bone's frame 0 world (TransformNormal), and the results are blended by the same
    /// influence weights the position and normal use. This follows the shipped weighted.fx. The sum is then mapped to engine
    /// space and normalized when non-zero. A vertex with no influences, or a non-finite vector, gives zero.
    /// </summary>
    public static Vector3 BindDirection(Vector3 local, IReadOnlyList<WarscapeWeightedInfluence> influences, IReadOnlyList<Matrix4x4> worlds)
    {
        ArgumentNullException.ThrowIfNull(influences);
        ArgumentNullException.ThrowIfNull(worlds);

        if (influences.Count == 0 || !float.IsFinite(local.X) || !float.IsFinite(local.Y) || !float.IsFinite(local.Z))
        {
            return Vector3.Zero;
        }

        Vector3 blended = Vector3.Zero;
        foreach (WarscapeWeightedInfluence influence in influences)
        {
            blended += influence.Weight * Vector3.TransformNormal(local, worlds[(int)influence.Joint]);
        }

        Vector3 engine = Shogun2AxisSystem.ToEngineDirection(blended);
        float length = engine.Length();
        return length > 0.0f ? engine / length : Vector3.Zero;
    }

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
