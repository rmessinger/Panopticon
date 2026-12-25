using System;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Golden and malformed tests for the Rise of Legends BH3 reader over wholly
/// synthetic in-memory fixtures; no installed game file participates. The
/// golden fixtures pin every geometry array, the preorder bone identity, the
/// exporter header, and the diagnostic behavior of known and unknown chunk
/// ids against hand-written literals.
/// </summary>
public sealed class Bh3LegendsFileTests
{
    private const string GoldenPath = "synthetic/golden-legends.bh3";

    private static readonly Vector3[] GoldenPositions =
    {
        new(0.5f, -2.25f, 3.75f),
        new(1.5f, 2.5f, -3.5f),
        new(-4.5f, 5.5f, 6.5f),
        new(7.25f, -8.5f, 9.125f),
    };

    // Non-unit lengths on purpose: the reader must return stored values, so
    // any hidden normalization would break the equality assertions.
    private static readonly Vector3[] GoldenNormals =
    {
        new(1.745f, 0f, 0f),
        new(0.6f, 0.8f, 0f),
        new(-0.5f, 0f, -0.5f),
        new(0.25f, -0.5f, 0.75f),
    };

    private static readonly Vector3[] GoldenTangents =
    {
        new(1f, 0.25f, -0.125f),
        new(-0.5f, 2f, 0.75f),
        new(0.125f, -0.25f, 1.5f),
        new(0.875f, 0f, -1.25f),
    };

    private static readonly Vector2[] GoldenUvs =
    {
        new(0f, 0f),
        new(1f, 0f),
        new(0.5f, 0.25f),
    };

    private static readonly ushort[] GoldenIndices = { 0, 1, 2 };

    // Render vertex 0 blends skin entries 0 and 1 across the two bones.
    private static readonly uint[] GoldenSkinReferences = { 0, 0, 1, 2 };
    private static readonly float[] GoldenSkinWeights = { 0.25f, 0.75f, 1f, 1f };

    [Fact]
    public void Golden_WeightedMesh_MatchesExpectedArraysBonesAndExporterVersion()
    {
        var file = Bh3LegendsFile.Read(BuildGoldenWeightedFile(), GoldenPath);

        Assert.True(file.Mesh.IsWeighted);
        Assert.Equal(4, file.Mesh.SkinEntryCount);
        Assert.Equal(3, file.Mesh.RenderVertexCount);
        Assert.Equal(1, file.Mesh.TriangleCount);
        Assert.Equal(GoldenPositions, file.Mesh.Positions.ToArray());
        Assert.Equal(GoldenNormals, file.Mesh.Normals.ToArray());
        Assert.Equal(GoldenUvs, file.Mesh.TextureCoordinates.ToArray());
        Assert.Equal(GoldenIndices, file.Mesh.Indices.ToArray());
        Assert.Equal(GoldenSkinReferences, file.Mesh.SkinVertexReferences.ToArray());
        Assert.Equal(GoldenSkinWeights, file.Mesh.SkinWeights.ToArray());

        Assert.Equal(2, file.Bones.Count);
        var origin = file.Bones[0];
        Assert.Equal(0, origin.Index);
        Assert.Equal(-1, origin.ParentIndex);
        Assert.Equal("origin", origin.Name);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), origin.LocalRotation);
        Assert.Equal(new Vector3(0f, 1f, 2f), origin.LocalTranslation);
        Assert.Equal(1f, origin.Scale);
        Assert.Equal(3u, origin.Flags);
        Assert.Equal(0, origin.VertexStart);
        Assert.Equal(2, origin.VertexCount);

        var blade = file.Bones[1];
        Assert.Equal(1, blade.Index);
        Assert.Equal(0, blade.ParentIndex);
        Assert.Equal("blade", blade.Name);
        Assert.Equal(new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), blade.LocalRotation);
        Assert.Equal(new Vector3(-1f, -2f, 0f), blade.LocalTranslation);
        Assert.Equal(0.5f, blade.Scale);
        Assert.Equal(513u, blade.Flags);
        Assert.Equal(2, blade.VertexStart);
        Assert.Equal(2, blade.VertexCount);

        Assert.Equal(11u, file.ExporterVersion);
        Assert.Equal(GoldenPath, file.FilePath);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void Golden_UnweightedMesh_SynthesizesIdentitySkinWithoutTangents()
    {
        var bytes = SyntheticBh3LegendsBuilder.Model(
            GoldenUnweightedMesh(),
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("root", 0, 3, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1f, 0)));
        var file = Bh3LegendsFile.Read(bytes, "synthetic/unweighted-legends.bh3");

        Assert.False(file.Mesh.IsWeighted);
        Assert.Equal(3, file.Mesh.SkinEntryCount);
        Assert.Equal(3, file.Mesh.RenderVertexCount);
        Assert.Equal(1, file.Mesh.TriangleCount);
        Assert.Equal(new uint[] { 0, 1, 2 }, file.Mesh.SkinVertexReferences.ToArray());
        Assert.Equal(new float[] { 1f, 1f, 1f }, file.Mesh.SkinWeights.ToArray());
        Assert.Equal(0u, file.ExporterVersion);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void BoneRecordWithBlock_ParsesAndIgnoresBlockContent()
    {
        var block = Enumerable.Range(1, 44).Select(i => (byte)i).ToArray();
        var bytes = SyntheticBh3LegendsBuilder.Model(
            GoldenUnweightedMesh(),
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("blocked", 0, 3, new Quaternion(0.25f, -0.5f, 0.125f, 1f), new Vector3(4f, -5f, 6f), 1f, 2, block)));
        var file = Bh3LegendsFile.Read(bytes, GoldenPath);

        var bone = Assert.Single(file.Bones);
        Assert.Equal("blocked", bone.Name);
        Assert.Equal(2u, bone.Flags);
        Assert.Equal(new Quaternion(0.25f, -0.5f, 0.125f, 1f), bone.LocalRotation);
        Assert.Equal(new Vector3(4f, -5f, 6f), bone.LocalTranslation);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void BoneRecordWithExtendedTailFlag_ParsesPastEightExtraBytes()
    {
        var bytes = SyntheticBh3LegendsBuilder.Model(
            GoldenUnweightedMesh(),
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("tailed", 0, 3, new Quaternion(0f, 0f, 0f, 1f), new Vector3(0f, 0f, 0f), 1f, SyntheticBh3LegendsBuilder.BoneFlagExtendedTail)));
        var file = Bh3LegendsFile.Read(bytes, GoldenPath);

        var bone = Assert.Single(file.Bones);
        Assert.Equal("tailed", bone.Name);
        Assert.Equal(SyntheticBh3LegendsBuilder.BoneFlagExtendedTail, bone.Flags);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void UnknownChunks_ReportIds_KnownContainersStaySilent()
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions.Take(3).ToArray()),
            SyntheticBh3LegendsBuilder.UnknownChunk(SyntheticBh3LegendsBuilder.UnknownMeshChunkId, SyntheticBh3LegendsBuilder.Concat(SyntheticBh3LegendsBuilder.U32(4), SyntheticBh3LegendsBuilder.U32(1), SyntheticBh3LegendsBuilder.U32(2), SyntheticBh3LegendsBuilder.U32(3), SyntheticBh3LegendsBuilder.U32(4))),
            SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
            SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices));
        var bytes = SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.ContainerChunk(10, "synthetic export"),
            mesh,
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("root", 0, 3, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1f, 0),
                SyntheticBh3LegendsBuilder.UnknownChunk(SyntheticBh3LegendsBuilder.UnknownBoneChunkId, new byte[] { 1, 2, 3, 4, 5 })),
            SyntheticBh3LegendsBuilder.UnknownChunk(SyntheticBh3LegendsBuilder.UnknownRootChunkAId, SyntheticBh3LegendsBuilder.U32(0x1234)),
            SyntheticBh3LegendsBuilder.UnknownChunk(SyntheticBh3LegendsBuilder.UnknownRootChunkBId, new byte[] { 9, 8, 7 }),
            SyntheticBh3LegendsBuilder.BoundsChunk());
        var file = Bh3LegendsFile.Read(bytes, GoldenPath);

        // Preorder walk: 110 inside the mesh, 113 inside the bone tree, then
        // the root trailers 70 and 90. The container (1000) and bounds (13)
        // subtrees are known and produce no diagnostic.
        Assert.Equal(
            new[] { 110, 113, 70, 90 },
            file.Diagnostics.Select(diagnostic => diagnostic.ChunkId).ToArray());
        Assert.All(file.Diagnostics, diagnostic => Assert.Equal("unknown_chunk_skipped", diagnostic.Reason));
        Assert.Equal(10u, file.ExporterVersion);
        Assert.Equal(3, file.Mesh.SkinEntryCount);
        Assert.False(file.Mesh.IsWeighted);
    }

    [Fact]
    public void TwoMeshBonePairs_FailsUnsupportedMultiPartRoot()
    {
        var secondMesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(new[] { new Vector3(17.5f, -18.25f, 19f) }),
            SyntheticBh3LegendsBuilder.NormalsChunk(new[] { new Vector3(0f, 0f, -1f) }),
            SyntheticBh3LegendsBuilder.UvChunk(new[] { new Vector2(0.25f, 0.5f) }),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 0, 0));
        var bytes = SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.ContainerChunk(11, "synthetic export"),
            GoldenUnweightedMesh(),
            SingleBoneTree("first", 3),
            secondMesh,
            SingleBoneTree("second", 1),
            SyntheticBh3LegendsBuilder.BoundsChunk());

        // The read throws instead of importing the first pair as a partial
        // single-pair model, so no mesh and no bone is returned.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => Bh3LegendsFile.Read(bytes, "synthetic/two-pair-legends.bh3"));
        Assert.Equal("multi_part_root", exception.Reason);
        Assert.Equal(SyntheticBh3LegendsBuilder.RootChunkId, exception.ChunkId);
        Assert.Equal(0L, exception.ChunkOffset);
        Assert.Equal("/0", exception.ChunkPath);
        Assert.Equal("synthetic/two-pair-legends.bh3", exception.FilePath);
    }

    [Theory]
    [InlineData("index_out_of_range")]
    [InlineData("index_count_not_triangle_multiple")]
    [InlineData("count_overruns_payload")]
    [InlineData("normal_count_mismatch")]
    [InlineData("skin_reference_out_of_range")]
    [InlineData("skin_vertex_unreferenced")]
    [InlineData("skin_weight_sum_invalid")]
    [InlineData("skin_chunks_unpaired")]
    [InlineData("skin_count_mismatch")]
    [InlineData("bone_coverage_incomplete")]
    [InlineData("bone_coverage_overlap")]
    [InlineData("bone_range_invalid")]
    [InlineData("non_finite_value")]
    [InlineData("coverage_mismatch")]
    public void MalformedFixture_FailsWithExpectedReason(string reason)
    {
        var bytes = BuildMalformed(reason);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => Bh3LegendsFile.Read(bytes, GoldenPath));
        Assert.Equal(reason, exception.Reason);
    }

    private static byte[] BuildGoldenWeightedFile()
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals),
            SyntheticBh3LegendsBuilder.TangentsChunk(GoldenTangents),
            SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(GoldenSkinReferences),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(GoldenSkinWeights));
        return SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.ContainerChunk(11, "synthetic export"),
            mesh,
            GoldenBoneNodes(),
            SyntheticBh3LegendsBuilder.BoundsChunk());
    }

    private static byte[] GoldenUnweightedMesh()
    {
        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions.Take(3).ToArray()),
            SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
            SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices));
    }

    private static byte[] GoldenBoneNodes()
    {
        // Preorder: origin covers skin entries 0 to 1, blade covers 2 to 3.
        // Blade carries flag 0x201, so its record ends with the 8-byte tail.
        return SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord("origin", 0, 2, new Quaternion(0f, 0f, 0f, 1f), new Vector3(0f, 1f, 2f), 1f, 3),
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("blade", 2, 2, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, 0f), 0.5f, 513)));
    }

    private static byte[] SingleBoneTree(string name, int vertexCount)
    {
        return SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord(name, 0, vertexCount, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1f, 0));
    }

    private static byte[] WeightedMesh(uint[] references, float[] weights)
    {
        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals),
            SyntheticBh3LegendsBuilder.TangentsChunk(GoldenTangents),
            SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(references),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(weights));
    }

    private static byte[] BuildMalformed(string reason)
    {
        switch (reason)
        {
            case "index_out_of_range":
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 3)),
                    SingleBoneTree("root", 3));
            case "index_count_not_triangle_multiple":
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0)),
                    SingleBoneTree("root", 3));
            case "count_overruns_payload":
                // The count claims 1000 skin entries; one 12-byte entry follows.
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.Chunk(
                            SyntheticBh3LegendsBuilder.PositionsChunkId,
                            SyntheticBh3LegendsBuilder.Concat(
                                SyntheticBh3LegendsBuilder.U32(1000),
                                SyntheticBh3LegendsBuilder.F32(0.5f),
                                SyntheticBh3LegendsBuilder.F32(-2.25f),
                                SyntheticBh3LegendsBuilder.F32(3.75f))),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices)),
                    SingleBoneTree("root", 3));
            case "normal_count_mismatch":
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(2).ToArray()),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices)),
                    SingleBoneTree("root", 3));
            case "skin_reference_out_of_range":
                return WithMeshAndTree(
                    WeightedMesh(new uint[] { 0, 0, 1, 9 }, new float[] { 0.5f, 0.5f, 1f, 1f }),
                    GoldenBoneNodes());
            case "skin_vertex_unreferenced":
                return WithMeshAndTree(
                    WeightedMesh(new uint[] { 0, 0, 1, 1 }, new float[] { 0.5f, 0.5f, 1f, 1f }),
                    GoldenBoneNodes());
            case "skin_weight_sum_invalid":
                return WithMeshAndTree(
                    WeightedMesh(new uint[] { 0, 0, 1, 2 }, new float[] { 0.5f, 0.25f, 1f, 1f }),
                    GoldenBoneNodes());
            case "skin_chunks_unpaired":
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals),
                        SyntheticBh3LegendsBuilder.TangentsChunk(GoldenTangents),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices),
                        SyntheticBh3LegendsBuilder.SkinReferenceChunk(GoldenSkinReferences)),
                    GoldenBoneNodes());
            case "skin_count_mismatch":
                // Four skin entries, three render vertices, no skin chunks.
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(GoldenPositions),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices)),
                    SingleBoneTree("root", 4));
            case "bone_coverage_incomplete":
                // Counts sum to the four skin entries, but entries 1 to 2
                // belong to no range: (0, 1) then (2, 2) and (3, 1) deeper in
                // the tree.
                return WithMeshAndTree(
                    WeightedMesh(GoldenSkinReferences, GoldenSkinWeights),
                    SyntheticBh3LegendsBuilder.BoneNode(
                        SyntheticBh3LegendsBuilder.BoneRecord("spine", 0, 1, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1f, 0),
                        SyntheticBh3LegendsBuilder.BoneNode(
                            SyntheticBh3LegendsBuilder.BoneRecord("heel", 2, 2, new Quaternion(1f, 0f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f), 1f, 0),
                            SyntheticBh3LegendsBuilder.BoneNode(
                                SyntheticBh3LegendsBuilder.BoneRecord("toe", 3, 1, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, -3f), 1f, 0)))));
            case "bone_coverage_overlap":
                // Counts sum to the three skin entries, but the child range
                // starts inside the root range.
                return WithMeshAndTree(
                    GoldenUnweightedMesh(),
                    SyntheticBh3LegendsBuilder.BoneNode(
                        SyntheticBh3LegendsBuilder.BoneRecord("spine", 0, 2, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1f, 0),
                        SyntheticBh3LegendsBuilder.BoneNode(
                            SyntheticBh3LegendsBuilder.BoneRecord("heel", 1, 1, new Quaternion(1f, 0f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f), 1f, 0))));
            case "bone_range_invalid":
                return WithMeshAndTree(GoldenUnweightedMesh(), SingleBoneTree("root", 4));
            case "non_finite_value":
                return WithMeshAndTree(
                    SyntheticBh3LegendsBuilder.MeshChunk(
                        SyntheticBh3LegendsBuilder.PositionsChunk(new[]
                        {
                            new Vector3(0.5f, -2.25f, 3.75f),
                            new Vector3(1.5f, 2.5f, -3.5f),
                            new Vector3(float.NaN, 5.5f, 6.5f),
                        }),
                        SyntheticBh3LegendsBuilder.NormalsChunk(GoldenNormals.Take(3).ToArray()),
                        SyntheticBh3LegendsBuilder.UvChunk(GoldenUvs),
                        SyntheticBh3LegendsBuilder.IndexChunk(GoldenIndices)),
                    SingleBoneTree("root", 3));
            case "coverage_mismatch":
                return SyntheticBh3LegendsBuilder.Model(
                        GoldenUnweightedMesh(),
                        SingleBoneTree("root", 3))[..^3];
            default:
                throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown malformed case.");
        }
    }

    private static byte[] WithMeshAndTree(byte[] mesh, byte[] boneTree)
    {
        return SyntheticBh3LegendsBuilder.Model(mesh, boneTree);
    }
}
