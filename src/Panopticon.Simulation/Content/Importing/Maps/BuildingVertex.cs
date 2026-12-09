#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Position, normal, and texture coordinates in map-local coordinates; U and V are texture repeats (one repeat = one texture tile).</summary>
public readonly record struct BuildingVertex(double X, double Y, double Z, double NormalX, double NormalY, double NormalZ, double U, double V)
{
    public BuildingVertex(double x, double y, double z, double normalX, double normalY, double normalZ)
        : this(x, y, z, normalX, normalY, normalZ, 0d, 0d)
    {
    }
}
