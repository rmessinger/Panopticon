#nullable enable

using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// One equipment mesh in the space of the bone it attaches to. Title-neutral: any format that yields these fields can
/// attach through <see cref="WarscapeEquipmentAttachment"/>. Positions and normals are source space (left-handed, Y up).
/// </summary>
/// <param name="Name">Item name, used in the sub-object name and in diagnostics.</param>
/// <param name="Bone">Index of the reference bone the item is skinned to with weight 1.</param>
/// <param name="Positions">Vertex positions in the bone's space.</param>
/// <param name="Normals">Vertex normals in the bone's space, one per position.</param>
/// <param name="TextureCoordinates">Texture coordinates as stored, one per position.</param>
/// <param name="Indices">Triangle list. Every index is below the position count.</param>
/// <param name="Material">Material of the whole item.</param>
/// <param name="Tangents">Tangent per position in the bone's space, or null when the source stores none. Null gives no tangent frame.</param>
/// <param name="Binormals">Binormal per position in the bone's space, or null when the source stores none. Same count rule as tangents.</param>
internal sealed record WarscapeEquipmentItem(
    string Name,
    uint Bone,
    IReadOnlyList<Vector3> Positions,
    IReadOnlyList<Vector3> Normals,
    IReadOnlyList<Vector2> TextureCoordinates,
    IReadOnlyList<uint> Indices,
    ImportedMaterial Material,
    IReadOnlyList<Vector3>? Tangents = null,
    IReadOnlyList<Vector3>? Binormals = null);
