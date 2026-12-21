#nullable enable

using System.Numerics;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Source-to-engine basis for SHOGUN 2 models: the source space is left-handed and Y-up with +Z
/// forward (deep dive section 3, "Model space" and "Handedness"). The map engine = (z, -x, y) mirrors X
/// and rotates Y-up onto Z-up, giving a determinant of -1, so triangle winding reverses.
/// </summary>
internal static class Shogun2AxisSystem
{
    public static Vector3 ToEnginePosition(Vector3 source)
    {
        return new Vector3(source.Z, -source.X, source.Y);
    }

    public static Vector3 ToEngineDirection(Vector3 source)
    {
        return new Vector3(source.Z, -source.X, source.Y);
    }
}
