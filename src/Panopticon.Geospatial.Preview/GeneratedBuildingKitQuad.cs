using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

/// <summary>A textured, outward-facing quad.</summary>
public sealed record GeneratedBuildingKitQuad(BuildingVertex BottomLeft, BuildingVertex BottomRight, BuildingVertex TopRight, BuildingVertex TopLeft, double NormalX, double NormalY, double NormalZ)
{
    /// <summary>Returns the two triangles with consistent outward winding.</summary>
    public (BuildingVertex A, BuildingVertex B, BuildingVertex C)[] Triangles()
    {
        var first = (BottomLeft, BottomRight, TopRight);
        var crossX = (BottomRight.Y - BottomLeft.Y) * (TopRight.Z - BottomLeft.Z) - (BottomRight.Z - BottomLeft.Z) * (TopRight.Y - BottomLeft.Y);
        var crossY = (BottomRight.Z - BottomLeft.Z) * (TopRight.X - BottomLeft.X) - (BottomRight.X - BottomLeft.X) * (TopRight.Z - BottomLeft.Z);
        var crossZ = (BottomRight.X - BottomLeft.X) * (TopRight.Y - BottomLeft.Y) - (BottomRight.Y - BottomLeft.Y) * (TopRight.X - BottomLeft.X);
        if (crossX * NormalX + crossY * NormalY + crossZ * NormalZ < 0)
        {
            first = (BottomRight, BottomLeft, TopLeft);
            return [first, (BottomRight, TopLeft, TopRight)];
        }

        return [first, (BottomLeft, TopRight, TopLeft)];
    }
}
