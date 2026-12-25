#nullable enable
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>A decoded vertex from a supported THREE KINGDOMS RMV2 layout.</summary>
public sealed record ThreeKingdomsRmv2Vertex(
    Vector3 Position,
    Vector3 Normal,
    Vector3 Tangent,
    Vector3 Bitangent,
    Vector2 TextureCoordinates0,
    Vector2? TextureCoordinates1);
