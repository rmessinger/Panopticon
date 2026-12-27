#nullable enable
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>A decoded vertex from a supported THREE KINGDOMS RMV2 layout.</summary>
/// <param name="BoneIndices">Raw skeleton bone indices. Empty for layouts without influences (format 0).</param>
/// <param name="BoneWeights">Normalized weights parallel to <paramref name="BoneIndices"/>. Sum to 1 when present.</param>
public sealed record ThreeKingdomsRmv2Vertex(
    Vector3 Position,
    Vector3 Normal,
    Vector3 Tangent,
    Vector3 Bitangent,
    Vector2 TextureCoordinates0,
    Vector2? TextureCoordinates1,
    IReadOnlyList<byte> BoneIndices,
    IReadOnlyList<float> BoneWeights);
