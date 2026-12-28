#nullable enable

namespace Panopticon.FileFormats.Pack;

/// <summary>One equipment record: a named rigid mesh body with a code, as stored.</summary>
/// <param name="Name">Equipment name as stored.</param>
/// <param name="Code">Equipment code as stored. Meaning not established.</param>
/// <param name="Mesh">Rigid mesh body read with the legacy rigid reader.</param>
public sealed record WarscapeWeightedEquipment(string Name, uint Code, WarscapeRigidMesh Mesh);
