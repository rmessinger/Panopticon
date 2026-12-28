using System.Numerics;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// One synthetic equipment record. The mesh body is written by <see cref="WarscapeRigidBuilder"/>, so the rigid
/// reader's layout is the reference. <see cref="Magic"/> and <see cref="Version"/> override the record header.
/// </summary>
internal sealed class WarscapeWeightedEquipmentSpec
{
    public uint Magic { get; init; } = WarscapeWeightedBuilder.Signature;

    public uint Version { get; init; } = 5;

    public string Name { get; init; } = "eq_helmet";

    public uint Code { get; init; } = 42;

    public WarscapeRigidMeshSpec Mesh { get; init; } = new()
    {
        Version = 5,
        DiffuseFlag = 1,
        Diffuse = @"RigidModels\DummyTextures\eq_diffuse",
        Vertices =
        [
            RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero),
            RigidVertexSpec.At(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero),
            RigidVertexSpec.At(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero),
        ],
        Indices = [0, 1, 2],
    };
}
