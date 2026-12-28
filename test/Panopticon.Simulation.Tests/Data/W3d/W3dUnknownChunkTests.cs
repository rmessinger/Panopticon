using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.W3d;
using Panopticon.Tools.W3dPatcher;
using Xunit;

namespace Panopticon.Tests.Data.W3d;

public class W3dUnknownChunkTests
{
    private const uint UnknownChunkType = 0x0B00;

    [Fact]
    public void TopLevelUnknownChunkIsPreservedByteExact()
    {
        var unknownData = new byte[] { 1, 2, 3, 4 };
        var input = Concat(
            Serialize(CreateMesh()),
            RawChunk(UnknownChunkType, 0x80000004u, unknownData),
            Serialize(CreateHLod()));

        var file = Parse(input);

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("W3D001", diagnostic.Code);
        Assert.Equal("W3dFile", diagnostic.ChunkPath);
        Assert.True(diagnostic.IsPreserved);

        var unknown = Assert.Single(file.Chunks.OfType<W3dUnknownChunk>());
        Assert.Equal(UnknownChunkType, unknown.RawChunkType);
        Assert.Equal(0x80000004u, unknown.RawSizeWord);
        Assert.Empty(file.RenderableObjects.OfType<W3dUnknownChunk>());

        Assert.Equal(input, WriteToBytes(file));
    }

    [Fact]
    public void NestedUnknownChunkIsSkippedWithUnpreservedDiagnostic()
    {
        var file = Parse(MeshWithNestedUnknown());

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("W3D001", diagnostic.Code);
        Assert.Equal("W3dFile/W3dMesh", diagnostic.ChunkPath);
        Assert.False(diagnostic.IsPreserved);
        Assert.Equal("Unknown chunk 0x0B00 (4 bytes)", diagnostic.Message);
        Assert.Empty(file.Chunks.OfType<W3dUnknownChunk>());
    }

    [Fact]
    public void UnknownChunkInsideListContainerIsSkipped()
    {
        var unknownChunk = RawChunk(UnknownChunkType, 0x80000002u, [9, 8]);
        var vertexMaterials = RawChunk((uint)W3dChunkType.W3D_CHUNK_VERTEX_MATERIALS, 0x80000000u | (uint)unknownChunk.Length, unknownChunk);
        var meshContent = Concat(ContentOf(Serialize(CreateMesh())), vertexMaterials);
        var input = RawChunk((uint)W3dChunkType.W3D_CHUNK_MESH, (uint)meshContent.Length, meshContent);

        var file = Parse(input);

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("W3D001", diagnostic.Code);
        Assert.Equal("W3dFile/W3dMesh/W3dVertexMaterials", diagnostic.ChunkPath);
        Assert.False(diagnostic.IsPreserved);
    }

    [Fact]
    public void TruncatedUnknownChunkThrows()
    {
        var input = RawChunk(UnknownChunkType, 100u, [1, 2, 3, 4]);

        Assert.Throws<InvalidDataException>(() => Parse(input));
    }

    [Fact]
    public void TruncatedKnownChunkStillThrows()
    {
        var mesh = Serialize(CreateMesh());
        var truncated = mesh[..(mesh.Length - 8)];

        Assert.Throws<EndOfStreamException>(() => Parse(truncated));
    }

    [Fact]
    public void PatcherRefusesFileWithNestedUnknownChunk()
    {
        var file = Parse(MeshWithNestedUnknown(), "nested.w3d");

        var exception = Assert.Throws<InvalidOperationException>(() => W3dUnderbodyPatcher.Patch(file));

        Assert.Contains("nested.w3d", exception.Message);
        Assert.Contains("Unknown chunk 0x0B00 (4 bytes)", exception.Message);
        Assert.Contains("W3dFile/W3dMesh", exception.Message);
        Assert.Contains("offset", exception.Message);
    }

    [Fact]
    public void PatcherKeepsTopLevelUnknownChunkOnHLodPath()
    {
        var unknownChunk = RawChunk(UnknownChunkType, 0x80000004u, [1, 2, 3, 4]);
        var input = Concat(
            Serialize(CreateHierarchy()),
            Serialize(CreateMesh()),
            unknownChunk,
            Serialize(CreateHLod()));

        var patched = W3dUnderbodyPatcher.Patch(Parse(input));

        Assert.Single(patched.Chunks.OfType<W3dUnknownChunk>());
        Assert.Single(patched.Diagnostics);
        var output = WriteToBytes(patched);
        Assert.True(output.AsSpan().IndexOf(unknownChunk) >= 0);
    }

    [Fact]
    public void PatcherKeepsTopLevelUnknownChunkOnSingleMeshPath()
    {
        var unknownChunk = RawChunk(UnknownChunkType, 0x80000004u, [1, 2, 3, 4]);
        var input = Concat(Serialize(CreateMesh()), unknownChunk);

        var patched = W3dUnderbodyPatcher.Patch(Parse(input));

        Assert.Single(patched.Chunks.OfType<W3dUnknownChunk>());
        Assert.Single(patched.Diagnostics);
        var output = WriteToBytes(patched);
        Assert.True(output.AsSpan().IndexOf(unknownChunk) >= 0);
    }

    private static W3dFile Parse(byte[] bytes, string filePath = "test.w3d")
    {
        using var stream = new MemoryStream(bytes);
        return W3dFile.FromStream(stream, filePath);
    }

    private static byte[] WriteToBytes(W3dFile file)
    {
        using var stream = new MemoryStream();
        file.WriteTo(stream);
        return stream.ToArray();
    }

    private static byte[] Serialize(params W3dChunk[] chunks)
    {
        using var stream = new MemoryStream();
        new W3dFile("serialize.w3d", chunks.ToList(), [], [], null, null).WriteTo(stream);
        return stream.ToArray();
    }

    private static byte[] ContentOf(byte[] chunk)
    {
        return chunk[8..];
    }

    private static byte[] RawChunk(uint type, uint sizeWord, params byte[] data)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header, type);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), sizeWord);
        return Concat(header, data);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return parts.SelectMany(part => part).ToArray();
    }

    private static byte[] MeshWithNestedUnknown()
    {
        var unknownChunk = RawChunk(UnknownChunkType, 0x80000004u, [1, 2, 3, 4]);
        var meshContent = Concat(ContentOf(Serialize(CreateMesh())), unknownChunk);
        return RawChunk((uint)W3dChunkType.W3D_CHUNK_MESH, (uint)meshContent.Length, meshContent);
    }

    private static W3dMesh CreateMesh()
    {
        return new W3dMesh(
            Header: new W3dMeshHeader3(
                Version: 0,
                Attributes: 0,
                MeshName: "Body",
                ContainerName: "Test",
                NumTris: 1,
                NumVertices: 3,
                NumMaterials: 0,
                NumDamageStages: 0,
                SortLevel: 0,
                PrelitVersion: 0,
                FutureCounts: 0,
                VertexChannels: W3dVertexChannels.Location | W3dVertexChannels.Normal,
                FaceChannels: W3dFaceChannels.Face,
                Min: Vector3.Zero,
                Max: Vector3.One,
                SphCenter: new Vector3(0.5f, 0.5f, 0.5f),
                SphRadius: 1.5f),
            UserText: null,
            Vertices: new W3dVector3List(W3dChunkType.W3D_CHUNK_VERTICES,
                [new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0)]),
            Normals: new W3dVector3List(W3dChunkType.W3D_CHUNK_VERTEX_NORMALS,
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ]),
            Vertices2: null,
            Normals2: null,
            Tangents: null,
            Bitangents: null,
            Influences: null,
            Triangles: new W3dTriangles([new W3dTriangle { VIndex0 = 0, VIndex1 = 1, VIndex2 = 2 }]),
            ShadeIndices: new W3dUInt32List(W3dChunkType.W3D_CHUNK_VERTEX_SHADE_INDICES, [0u, 0, 0]),
            MaterialInfo: new W3dMaterialInfo(
                PassCount: 0,
                VertexMaterialCount: 0,
                ShaderCount: 0,
                TextureCount: 0),
            VertexMaterials: null,
            Shaders: null,
            ShadersPs2: null,
            Textures: null,
            MaterialPasses: [],
            AabTree: null,
            ShaderMaterials: null,
            PrelitVertex: null,
            PrelitLightMapMultiPass: null,
            PrelitLightMapMultiTexture: null,
            PrelitUnlit: null);
    }

    private static W3dHierarchyDef CreateHierarchy()
    {
        return new W3dHierarchyDef(
            new W3dHierarchy(65538, "Body", 1, Vector3.Zero),
            new W3dPivots(
            [
                new W3dPivot("ROOTTRANSFORM", -1, Vector3.Zero, Vector3.Zero, Quaternion.Identity)
            ]),
            PivotFixups: null);
    }

    private static W3dHLod CreateHLod()
    {
        return new W3dHLod(
            new W3dHLodHeader(65536, 1, "Body", "Body"),
        [
            new W3dHLodArray(
                new W3dHLodArrayHeader(1, 100000.0f),
            [
                new W3dHLodSubObject(0, "Test.Body")
            ])
        ],
            Aggregate: null,
            Proxy: null);
    }
}
