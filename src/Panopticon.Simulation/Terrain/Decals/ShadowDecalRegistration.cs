using System.Numerics;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.Terrain.Decals;

internal static class ShadowDecalRegistration
{
    internal static ShadowDecal Create(
        uint id,
        ObjectShadowType shadow,
        string texture,
        float sizeX,
        float sizeY,
        Vector2 center,
        AxisAlignedBoundingBox? modelBounds,
        float majorRadius)
    {
        if (shadow != ObjectShadowType.ShadowDecal)
        {
            return null;
        }

        // Assumption: Generals decal sizes are half-extents; absent sizes use model extents or the geometry diameter.
        var defaults = modelBounds is { } bounds
            ? new Vector2((bounds.Max.X - bounds.Min.X) / 2, (bounds.Max.Y - bounds.Min.Y) / 2)
            : new Vector2(majorRadius);
        return new ShadowDecal(id, string.IsNullOrEmpty(texture) ? "shadow" : texture, center,
            new Vector2(sizeX == 0 ? defaults.X : sizeX, sizeY == 0 ? defaults.Y : sizeY));
    }
}
