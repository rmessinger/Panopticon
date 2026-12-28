#nullable enable
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>One part of a weighted mesh: its vertices and a triangle list indexing them.</summary>
/// <param name="Name">Part name as stored.</param>
/// <param name="Vertices">Vertices in stored order.</param>
/// <param name="Indices">Triangle list. Every index is below the vertex count.</param>
public sealed record WarscapeWeightedPart(
    string Name,
    IReadOnlyList<WarscapeWeightedVertex> Vertices,
    IReadOnlyList<uint> Indices);
