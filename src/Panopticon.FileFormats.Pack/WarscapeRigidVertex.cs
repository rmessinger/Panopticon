#nullable enable
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One 80-byte rigid vertex in source space. The six trailing unknown floats are consumed but not kept.
/// </summary>
public sealed record WarscapeRigidVertex(
    Vector3 Position,
    Vector3 Normal,
    Vector2 TextureCoordinates,
    Vector3 Tangent,
    Vector3 Binormal);
