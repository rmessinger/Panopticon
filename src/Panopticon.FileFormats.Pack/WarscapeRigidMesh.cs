#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One mesh record of a legacy EMPIRE or NAPOLEON <c>.rigid_model</c>: three texture slots, shader parameters,
/// vertices, and indices. Positions and normals are source space (left-handed, Y up); the importer converts them.
/// </summary>
public sealed class WarscapeRigidMesh
{
    /// <summary>Largest parameter count accepted per list; larger counts mean the layout is misread.</summary>
    internal const int MaxParameterCount = 64;

    private const int VertexBytes = 80;

    private WarscapeRigidMesh(
        uint version,
        WarscapeRigidTexture diffuse,
        WarscapeRigidTexture normal,
        WarscapeRigidTexture gloss,
        string unknownName,
        IReadOnlyList<WarscapeRigidFloatParameter> floatParameters,
        IReadOnlyList<WarscapeRigidVectorParameter> vectorParameters,
        IReadOnlyList<WarscapeRigidVertex> vertices,
        IReadOnlyList<uint> indices)
    {
        Version = version;
        Diffuse = diffuse;
        Normal = normal;
        Gloss = gloss;
        UnknownName = unknownName;
        FloatParameters = floatParameters;
        VectorParameters = vectorParameters;
        Vertices = vertices;
        Indices = indices;
    }

    /// <summary>Record version, 4 or 5.</summary>
    public uint Version { get; }

    public WarscapeRigidTexture Diffuse { get; }

    public WarscapeRigidTexture Normal { get; }

    public WarscapeRigidTexture Gloss { get; }

    /// <summary>Usually empty. Also holds ambient-occlusion names or <c>test_white</c>; meaning not established, kept as read.</summary>
    public string UnknownName { get; }

    public IReadOnlyList<WarscapeRigidFloatParameter> FloatParameters { get; }

    public IReadOnlyList<WarscapeRigidVectorParameter> VectorParameters { get; }

    public IReadOnlyList<WarscapeRigidVertex> Vertices { get; }

    /// <summary>Triangle list. Every index is below <see cref="Vertices"/> count.</summary>
    public IReadOnlyList<uint> Indices { get; }

    /// <summary>
    /// Reads the mesh body: everything after the version field. Shared with the weighted-mesh reader, which
    /// places a name and a count between the version and the textures and then calls this method.
    /// </summary>
    internal static WarscapeRigidMesh ReadBody(WarscapeRigidByteReader reader, uint version)
    {
        ArgumentNullException.ThrowIfNull(reader);

        WarscapeRigidTexture diffuse = ReadTexture(reader);
        WarscapeRigidTexture normal = ReadTexture(reader);
        WarscapeRigidTexture gloss = ReadTexture(reader);
        string unknownName = reader.ReadString();
        IReadOnlyList<WarscapeRigidFloatParameter> floatParameters = ReadFloatParameters(reader);
        IReadOnlyList<WarscapeRigidVectorParameter> vectorParameters = ReadVectorParameters(reader);
        IReadOnlyList<WarscapeRigidVertex> vertices = ReadVertices(reader);
        IReadOnlyList<uint> indices = ReadIndices(reader, vertices.Count);

        return new WarscapeRigidMesh(
            version,
            diffuse,
            normal,
            gloss,
            unknownName,
            floatParameters,
            vectorParameters,
            vertices,
            indices);
    }

    private static WarscapeRigidTexture ReadTexture(WarscapeRigidByteReader reader)
    {
        byte flag = reader.ReadByte();
        if (flag > 1)
        {
            throw reader.Invalid($"texture flag {flag} is neither 0 (bare name) nor 1 (path)");
        }

        return new WarscapeRigidTexture(flag == 1, reader.ReadString());
    }

    private static IReadOnlyList<WarscapeRigidFloatParameter> ReadFloatParameters(WarscapeRigidByteReader reader)
    {
        int count = ReadParameterCount(reader, "float parameter");
        var parameters = new List<WarscapeRigidFloatParameter>(count);
        for (int index = 0; index < count; index++)
        {
            string name = reader.ReadString();
            parameters.Add(new WarscapeRigidFloatParameter(name, reader.ReadSingle()));
        }

        return parameters;
    }

    private static IReadOnlyList<WarscapeRigidVectorParameter> ReadVectorParameters(WarscapeRigidByteReader reader)
    {
        int count = ReadParameterCount(reader, "vector parameter");
        var parameters = new List<WarscapeRigidVectorParameter>(count);
        for (int index = 0; index < count; index++)
        {
            string name = reader.ReadString();
            var value = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            parameters.Add(new WarscapeRigidVectorParameter(name, value));
        }

        return parameters;
    }

    private static int ReadParameterCount(WarscapeRigidByteReader reader, string what)
    {
        uint count = reader.ReadUInt32();
        if (count > MaxParameterCount)
        {
            throw reader.Invalid($"{what} count {count} exceeds {MaxParameterCount}");
        }

        return (int)count;
    }

    private static IReadOnlyList<WarscapeRigidVertex> ReadVertices(WarscapeRigidByteReader reader)
    {
        uint count = reader.ReadUInt32();
        reader.Require((long)count * VertexBytes, "vertex block");
        var vertices = new List<WarscapeRigidVertex>((int)count);
        for (uint index = 0; index < count; index++)
        {
            var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var normal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var uv = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            var tangent = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var binormal = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            // Six trailing floats follow the binormal. Their meaning is not established and the importer does not use them.
            reader.Skip(6 * 4);
            vertices.Add(new WarscapeRigidVertex(position, normal, uv, tangent, binormal));
        }

        return vertices;
    }

    private static IReadOnlyList<uint> ReadIndices(WarscapeRigidByteReader reader, int vertexCount)
    {
        uint count = reader.ReadUInt32();
        if (count % 3 != 0)
        {
            throw reader.Invalid($"index count {count} is not a multiple of 3");
        }

        reader.Require((long)count * 4, "index block");
        var indices = new uint[count];
        for (int index = 0; index < indices.Length; index++)
        {
            uint value = reader.ReadUInt32();
            if (value >= vertexCount)
            {
                throw reader.Invalid($"index {value} is not below the vertex count {vertexCount}");
            }

            indices[index] = value;
        }

        return indices;
    }
}
