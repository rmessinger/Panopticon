#nullable enable
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One weighted vertex. It has no model-space position or normal: each influence carries a position and a normal in
/// its joint's local space, and the importer combines them with the skeleton.
/// </summary>
/// <param name="TextureCoordinates">Texture coordinates as stored. Observed range -1 to 2.93.</param>
/// <param name="VectorA">Three floats of unestablished meaning, kept as read.</param>
/// <param name="VectorB">Three floats of unestablished meaning, kept as read.</param>
/// <param name="Influences">One to eight influences in stored order.</param>
public sealed record WarscapeWeightedVertex(
    Vector2 TextureCoordinates,
    Vector3 VectorA,
    Vector3 VectorB,
    IReadOnlyList<WarscapeWeightedInfluence> Influences);

/// <summary>One joint influence. Weights of a vertex are non-negative and sum to 1 within 0.001.</summary>
/// <param name="Joint">Joint index as stored. Not range-checked here; the reader has no skeleton.</param>
/// <param name="Position">Position in the joint's local space.</param>
/// <param name="Normal">Normal in the joint's local space.</param>
/// <param name="Weight">Influence weight.</param>
public sealed record WarscapeWeightedInfluence(uint Joint, Vector3 Position, Vector3 Normal, float Weight);
