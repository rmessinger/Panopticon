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
        Vector2 offset,
        AxisAlignedBoundingBox? modelBounds,
        float majorRadius,
        bool hasRenderableModel = true)
    {
        if (shadow != ObjectShadowType.ShadowDecal || !hasRenderableModel)
        {
            return null;
        }

        // Generals defines ShadowSizeX/Y as world-space extents, so convert them to half-extents.
        var defaults = modelBounds is { } bounds
            ? new Vector2((bounds.Max.X - bounds.Min.X) / 2, (bounds.Max.Y - bounds.Min.Y) / 2)
            : new Vector2(majorRadius);
        return new ShadowDecal(id, string.IsNullOrEmpty(texture) ? "shadow" : texture, center + offset,
            new Vector2(sizeX == 0 ? defaults.X : sizeX / 2, sizeY == 0 ? defaults.Y : sizeY / 2));
    }
}
