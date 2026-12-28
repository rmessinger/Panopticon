using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// One synthetic rigid mesh record. The count and character-length overrides write a value without the data it
/// describes, so corrupt-input tests can state a length the file does not hold.
/// </summary>
internal sealed class WarscapeRigidMeshSpec
{
    public uint Magic { get; init; } = WarscapeRigidBuilder.Signature;

    public uint Version { get; init; } = 4;

    public byte DiffuseFlag { get; init; }

    public string Diffuse { get; init; } = "dummy_diffuse";

    public string Normal { get; init; } = string.Empty;

    public string Gloss { get; init; } = string.Empty;

    public string UnknownName { get; init; } = string.Empty;

    public IReadOnlyList<(string Name, float Value)> FloatParameters { get; init; } = Array.Empty<(string, float)>();

    public IReadOnlyList<(string Name, Vector4 Value)> VectorParameters { get; init; } = Array.Empty<(string, Vector4)>();

    public IReadOnlyList<RigidVertexSpec> Vertices { get; init; } = Array.Empty<RigidVertexSpec>();

    public IReadOnlyList<uint> Indices { get; init; } = Array.Empty<uint>();

    /// <summary>Written as the diffuse character count with no characters after it when set.</summary>
    public ushort? DiffuseCharCountField { get; init; }

    /// <summary>Written as the vertex count; the vertices actually written follow.</summary>
    public uint? VertexCountField { get; init; }

    /// <summary>Written as the index count; the indices actually written follow.</summary>
    public uint? IndexCountField { get; init; }
}
