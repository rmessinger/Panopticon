#nullable enable
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>A mesh section in a THREE KINGDOMS RMV2 model.</summary>
public sealed class ThreeKingdomsRmv2Mesh
{
    internal ThreeKingdomsRmv2Mesh(
        int index,
        long offset,
        ushort materialType,
        ushort vertexFormat,
        int stride,
        bool supported,
        string shaderName,
        string modelName,
        string textureDirectory,
        Vector3 pivot,
        IReadOnlyList<(uint Type, string Path)> textures,
        IReadOnlyList<ThreeKingdomsRmv2Vertex> vertices,
        int vertexCount,
        int indexCount,
        ushort[] indices,
        uint sectionSize)
    {
        Index = index;
        Offset = offset;
        MaterialType = materialType;
        VertexFormat = vertexFormat;
        Stride = stride;
        IsSupportedLayout = supported;
        ShaderName = shaderName;
        ModelName = modelName;
        TextureDirectory = textureDirectory;
        Pivot = pivot;
        Textures = textures;
        Vertices = vertices;
        VertexCount = vertexCount;
        IndexCount = indexCount;
        Indices = indices;
        SectionSize = sectionSize;
    }

    /// <summary>Mesh index within its LOD.</summary>
    public int Index { get; }

    /// <summary>Absolute mesh section offset.</summary>
    public long Offset { get; }

    /// <summary>Material type identifier.</summary>
    public ushort MaterialType { get; }

    /// <summary>Vertex format identifier.</summary>
    public ushort VertexFormat { get; }

    /// <summary>Decoded vertex stride in bytes.</summary>
    public int Stride { get; }

    /// <summary>True when material and vertex layout are supported.</summary>
    public bool IsSupportedLayout { get; }

    /// <summary>Shader name.</summary>
    public string ShaderName { get; }

    /// <summary>Model name.</summary>
    public string ModelName { get; }

    /// <summary>Texture directory.</summary>
    public string TextureDirectory { get; }

    /// <summary>Mesh pivot, not applied to vertex positions.</summary>
    public Vector3 Pivot { get; }

    /// <summary>Typed texture paths.</summary>
    public IReadOnlyList<(uint Type, string Path)> Textures { get; }

    /// <summary>Decoded vertices for supported layouts.</summary>
    public IReadOnlyList<ThreeKingdomsRmv2Vertex> Vertices { get; }

    /// <summary>Vertex count in the source mesh.</summary>
    public int VertexCount { get; }

    /// <summary>Index count in the source mesh.</summary>
    public int IndexCount { get; }

    /// <summary>Triangle indices.</summary>
    public ushort[] Indices { get; }

    internal uint SectionSize { get; }
}
