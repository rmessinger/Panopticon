#nullable enable

using System;
using System.Numerics;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// The one Legends source-to-engine coordinate boundary. Stored BH3 data is Z-up with units
/// facing +X and joints named "R" at +Y; read as right-handed, as the engine does, that is the
/// anatomical left, so a pass-through import renders every model mirrored; the engine expects
/// the right side at -Y. The boundary reflects Y exactly once, at import: positions, directions
/// (normals), and translations map (x, y, z) to (x, -y, z); rotations map the quaternion
/// (x, y, z, w) to (-x, y, -z, w); every triangle swaps its second and third index because
/// reflection flips winding. UVs and scales are untouched. Applied only at the importer
/// boundary: the reader stays raw, and any future consumer of stored tangents (chunk 8) or
/// animation keys must convert through this class too.
/// </summary>
internal static class RiseOfLegendsCoordinates
{
    /// <summary>Reflects Y; the map is its own inverse, so it converts in both directions.</summary>
    internal static Vector3 TransformPosition(Vector3 value)
    {
        return new Vector3(value.X, -value.Y, value.Z);
    }

    /// <summary>Conjugates a rotation by the Y reflection: (x, y, z, w) to (-x, y, -z, w).</summary>
    internal static Quaternion TransformRotation(Quaternion value)
    {
        return new Quaternion(-value.X, value.Y, -value.Z, value.W);
    }

    /// <summary>Swaps the second and third index of every triangle in place; reflection flips winding.</summary>
    internal static void TransformIndices(ushort[] indices)
    {
        ArgumentNullException.ThrowIfNull(indices);

        for (var triangle = 0; triangle + 2 < indices.Length; triangle += 3)
        {
            (indices[triangle + 1], indices[triangle + 2]) = (indices[triangle + 2], indices[triangle + 1]);
        }
    }
}
