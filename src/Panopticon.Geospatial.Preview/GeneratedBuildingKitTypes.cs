using System.Collections.Generic;

namespace Panopticon.Geospatial.Preview;

/// <summary>A horizontal point in game units.</summary>
public readonly record struct GeneratedBuildingKitPoint(double X, double Y);

/// <summary>Coordinates and height parameters for a gabled roof.</summary>
public sealed record GeneratedBuildingKitRoofFrame(GeneratedBuildingKitPoint Origin, GeneratedBuildingKitPoint Axis, GeneratedBuildingKitPoint Perpendicular, double RidgeUMin, double RidgeUMax, double TMax, double RidgeZ, double Pitch);

/// <summary>Door placement and optional skip details.</summary>
public sealed record GeneratedBuildingKitDoor(GeneratedBuildingKitQuad? Quad, string? SkipReason, int EdgeIndex, double SCenter, double HalfWidth, GeneratedBuildingKitPoint? Center);

/// <summary>Window quads and counts of placement skips.</summary>
public sealed record GeneratedBuildingKitWindows(IReadOnlyList<GeneratedBuildingKitQuad> Quads, IReadOnlyDictionary<string, int> Skips);

/// <summary>Chimney faces and optional skip detail.</summary>
public sealed record GeneratedBuildingKitChimney(IReadOnlyList<GeneratedBuildingKitQuad> Faces, string? SkipReason);
