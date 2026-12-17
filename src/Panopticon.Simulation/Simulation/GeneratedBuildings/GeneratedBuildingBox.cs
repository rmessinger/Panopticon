#nullable enable

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>Oriented box approximating a building: centre in map XY, yaw in radians, half extents, and the Z range from base to eave.</summary>
internal readonly record struct GeneratedBuildingBox(
    float CenterX,
    float CenterY,
    float Yaw,
    float HalfLength,
    float HalfWidth,
    float BaseZ,
    float Height);
