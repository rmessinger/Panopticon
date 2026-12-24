using System;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Golden and malformed tests for the accepted BH3 reader over wholly
/// synthetic in-memory fixtures; no installed game file participates. The
/// golden fixture pins the chunk tree, the preorder bone identity (duplicate
/// names and a zero-vertex node included), and every geometry array against
/// hand-written literals. All six fixture normals are distinct and the pad
/// block after the packed float3 array is nonzero, so a stride-16 reading of
/// the packed block would surface pad bytes as components and the equality
/// assertions would fail: the tests catch an incorrect normal stride.
/// </summary>
public sealed class Bh3FileTests
{
    private const string GoldenPath = "synthetic/golden.bh3";

    private static readonly Vector4[] GoldenPositions =
    {
        new(0.5f, -2.25f, 3.75f, 1f),
        new(1.5f, 2.5f, -3.5f, 1f),
        new(-4.5f, 5.5f, 6.5f, 1f),
        new(7.25f, -8.5f, 9.125f, 1f),
        new(-10.5f, 11f, -12.25f, 1f),
        new(13.5f, -14.75f, 15f, 1f),
    };

    private static readonly Vector3[] GoldenNormals =
    {
        new(1f, 0f, 0f),
        new(0f, -1f, 0f),
        new(0f, 0f, 1f),
        new(0.6f, 0.8f, 0f),
        new(-0.5f, 0f, -0.5f),
        new(0.25f, -0.5f, 0.75f),
    };

    private static readonly Vector2[] GoldenUvs =
    {
        new(0f, 0f),
        new(1f, 0f),
        new(0.5f, 0.25f),
        new(1f, 1f),
        new(0.125f, 0.875f),
        new(0.75f, 0.5f),
    };

    private static readonly ushort[] GoldenIndices = { 0, 1, 2, 0, 2, 3, 3, 4, 5, 5, 2, 1 };

    [Fact]
    public void Golden_ChunkTree_MatchesExpectedIdsSizesAndOrder()
    {
        var bytes = BuildGoldenFile();
        var file = Bh3File.Read(bytes, GoldenPath);

        Assert.Equal(bytes.Length, file.RootChunk.Size);
        Assert.Equal(SyntheticBh3Builder.RootChunkId, file.RootChunk.Id);
        Assert.Equal(2, file.RootChunk.DeclaredChildCount);
        Assert.Equal(
            new ushort[] { SyntheticBh3Builder.MeshChunkId, SyntheticBh3Builder.BoneNodeChunkId },
            file.RootChunk.Children.Select(child => child.Id).ToArray());

        var mesh = file.RootChunk.Children[0];
        Assert.Equal(320, mesh.Size);
        Assert.Equal(
            new ushort[] { 2, 3, 4, 5 },
            mesh.Children.Select(child => child.Id).ToArray());

        // positions: 8 header + u32 count + 6 * 16; normals: 8 + u32 count +
        // 6 * 12 packed + 6 * 4 pad; uvs: 8 + u32 count + 6 * 8; indices:
        // 8 + u32 count + 12 * 2. The 108-byte normals chunk pins the packed
        // block plus the separate pad at the chunk level.
        Assert.Equal(108, mesh.Children[0].Size);
        Assert.Equal(108, mesh.Children[1].Size);
        Assert.Equal(60, mesh.Children[2].Size);
        Assert.Equal(36, mesh.Children[3].Size);

        Assert.Equal(GoldenPath, file.FilePath);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void Golden_Geometry_MatchesIndependentLiterals()
    {
        var file = ReadGolden();

        Assert.Equal(6, file.Mesh.VertexCount);
        Assert.Equal(12, file.Mesh.IndexCount);
        Assert.Equal(4, file.Mesh.TriangleCount);

        Assert.Equal(GoldenPositions, file.Mesh.Positions.ToArray());
        Assert.Equal(GoldenNormals, file.Mesh.Normals.ToArray());
        Assert.Equal(GoldenUvs, file.Mesh.TextureCoordinates.ToArray());
        Assert.Equal(GoldenIndices, file.Mesh.Indices.ToArray());

        // Fixture guard: with distinct normals and a nonzero pad, any stride
        // error in the packed float3 block produces different values, so the
        // equality assertions above cannot pass vacuously.
        Assert.Equal(6, GoldenNormals.Distinct().Count());
    }

    [Fact]
    public void Golden_PadBlockIsNonzeroSoAStride16ReadingCannotMatch()
    {
        var bytes = BuildGoldenFile();

        // The normals chunk begins after the root header, mesh header, and
        // the 108-byte positions chunk, at byte 124. Its header occupies 8
        // bytes and the u32 count 4, and 6 packed float3 normals occupy 72,
        // so the separate 6 * 4 pad block starts at byte 208 of the file.
        int padStart = 124 + 8 + 4 + 6 * 12;
        Assert.All(Enumerable.Range(0, 24), i => Assert.NotEqual((byte)0, bytes[padStart + i]));
    }

    [Fact]
    public void Golden_Bones_MatchExpectedPreorderHierarchyDuplicateNamesAndZeroVertexNode()
    {
        var file = ReadGolden();

        Assert.Equal(4, file.Bones.Count);

        var spine = file.Bones[0];
        Assert.Equal(0, spine.Index);
        Assert.Equal(-1, spine.ParentIndex);
        Assert.Equal("spine", spine.Name);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), spine.LocalRotation);
        Assert.Equal(new Vector3(1f, 2f, 3f), spine.LocalTranslation);
        Assert.Equal(0f, spine.DuplicateRotationX);
        Assert.Equal(0, spine.VertexStart);
        Assert.Equal(2, spine.VertexCount);
        Assert.Equal(new[] { 1, 3 }, spine.ChildIndices);

        var leafNode = file.Bones[1];
        Assert.Equal(1, leafNode.Index);
        Assert.Equal(0, leafNode.ParentIndex);
        Assert.Equal("leaf", leafNode.Name);
        Assert.Equal(new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), leafNode.LocalRotation);
        Assert.Equal(new Vector3(-1f, -2f, -3f), leafNode.LocalTranslation);
        Assert.Equal(0.5f, leafNode.DuplicateRotationX);
        Assert.Equal(2, leafNode.VertexStart);
        Assert.Equal(0, leafNode.VertexCount);
        Assert.Equal(new[] { 2 }, leafNode.ChildIndices);

        // The second "leaf" repeats the hierarchy node's label; the preorder
        // index, not the name, is the identity.
        var leafCarrier = file.Bones[2];
        Assert.Equal(2, leafCarrier.Index);
        Assert.Equal(1, leafCarrier.ParentIndex);
        Assert.Equal("leaf", leafCarrier.Name);
        Assert.Equal(new Quaternion(0.25f, -0.5f, 0.125f, 1f), leafCarrier.LocalRotation);
        Assert.Equal(new Vector3(4f, -5f, 6f), leafCarrier.LocalTranslation);
        Assert.Equal(0.25f, leafCarrier.DuplicateRotationX);
        Assert.Equal(2, leafCarrier.VertexStart);
        Assert.Equal(2, leafCarrier.VertexCount);
        Assert.Empty(leafCarrier.ChildIndices);

        var heel = file.Bones[3];
        Assert.Equal(3, heel.Index);
        Assert.Equal(0, heel.ParentIndex);
        Assert.Equal("heel", heel.Name);
        Assert.Equal(new Quaternion(1f, 0f, 0f, 0f), heel.LocalRotation);
        Assert.Equal(new Vector3(0.5f, 0.25f, -0.75f), heel.LocalTranslation);
        Assert.Equal(1f, heel.DuplicateRotationX);
        Assert.Equal(4, heel.VertexStart);
        Assert.Equal(2, heel.VertexCount);
        Assert.Empty(heel.ChildIndices);
    }

    [Fact]
    public void TrailingByteAfterRoot_FailsCoverageMismatch()
    {
        var bytes = SyntheticBh3Builder.Concat(BuildGoldenFile(), new byte[] { 0xab });

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "coverage_mismatch");
        Assert.Equal(SyntheticBh3Builder.RootChunkId, exception.ChunkId);
    }

    [Fact]
    public void TruncatedTail_FailsCoverageMismatch()
    {
        var bytes = BuildGoldenFile()[..^3];

        AssertClassified<BigHugeGamesMalformedException>(bytes, "coverage_mismatch");
    }

    [Fact]
    public void UndersizedFile_FailsTruncatedHeader()
    {
        AssertClassified<BigHugeGamesMalformedException>(new byte[] { 0x01, 0x02, 0x03, 0x04 }, "truncated_header");
    }

    [Fact]
    public void RootChunkIdNotZero_FailsRootChunkInvalid()
    {
        // Id 20 is outside the required BH3 ids, so the payload resolver does
        // not reinterpret the root extent as a data chunk.
        var bytes = SyntheticBh3Builder.Chunk(20, Array.Empty<byte>(), GoldenMesh(), GoldenRootBoneNodes());

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "root_chunk_invalid");
        Assert.Equal(20, exception.ChunkId);
    }

    [Fact]
    public void RootWithoutCompletePair_FailsRootChildrenInvalid()
    {
        var bytes = SyntheticBh3Builder.Model(GoldenMesh());

        AssertClassified<BigHugeGamesMalformedException>(bytes, "root_children_invalid");
    }

    [Fact]
    public void PositionCountOverrunsPayload_FailsCountOverrunsPayload()
    {
        // The count claims 1000 vertices; one 16-byte vertex follows.
        var payload = SyntheticBh3Builder.Concat(
            SyntheticBh3Builder.U32(1000),
            SyntheticBh3Builder.F32(0.5f),
            SyntheticBh3Builder.F32(-2.25f),
            SyntheticBh3Builder.F32(3.75f),
            SyntheticBh3Builder.F32(1f));
        var mesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.Chunk(SyntheticBh3Builder.PositionsChunkId, payload),
            SyntheticBh3Builder.NormalsChunk(GoldenNormals),
            SyntheticBh3Builder.UvChunk(GoldenUvs),
            SyntheticBh3Builder.IndexChunk(GoldenIndices));
        var bytes = SyntheticBh3Builder.Model(mesh, GoldenRootBoneNodes());

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "count_overruns_payload");
        Assert.Equal(SyntheticBh3Builder.PositionsChunkId, exception.ChunkId);
    }

    [Fact]
    public void CountPayloadTooSmallForU32_FailsCountTruncated()
    {
        var mesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.Chunk(SyntheticBh3Builder.PositionsChunkId, new byte[] { 0x06, 0x00 }),
            SyntheticBh3Builder.NormalsChunk(GoldenNormals),
            SyntheticBh3Builder.UvChunk(GoldenUvs),
            SyntheticBh3Builder.IndexChunk(GoldenIndices));
        var bytes = SyntheticBh3Builder.Model(mesh, GoldenRootBoneNodes());

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "count_truncated");
        Assert.Equal(SyntheticBh3Builder.PositionsChunkId, exception.ChunkId);
    }

    [Fact]
    public void PositionWNotOne_FailsPositionWNotOne()
    {
        var positions = GoldenPositions.ToArray();
        positions[3] = new Vector4(7.25f, -8.5f, 9.125f, 2f);
        var bytes = SyntheticBh3Builder.Model(
            SyntheticBh3Builder.MeshChunk(
                SyntheticBh3Builder.PositionsChunk(positions),
                SyntheticBh3Builder.NormalsChunk(GoldenNormals),
                SyntheticBh3Builder.UvChunk(GoldenUvs),
                SyntheticBh3Builder.IndexChunk(GoldenIndices)),
            GoldenRootBoneNodes());

        AssertClassified<BigHugeGamesMalformedException>(bytes, "position_w_not_one");
    }

    [Fact]
    public void OverlappingBoneRanges_FailsBoneCoverageOverlap()
    {
        // Counts sum to the four vertices, but the child range starts inside
        // the root range.
        var bones = SyntheticBh3Builder.BoneNode(
            SyntheticBh3Builder.BoneRecord("spine", 0, 2, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f)),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("heel", 1, 2, new Quaternion(1f, 0f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f))));
        var bytes = SyntheticBh3Builder.Model(GoldenMesh(GoldenPositions.Take(4).ToArray(), new ushort[] { 0, 1, 2 }), bones);

        AssertClassified<BigHugeGamesMalformedException>(bytes, "bone_coverage_overlap");
    }

    [Fact]
    public void BoneRangeGap_FailsBoneCoverageIncomplete()
    {
        // Counts sum to the six vertices, but vertices 1 to 3 belong to no
        // range: (0, 1) then (3, 2) and (3, 3) deeper in the tree.
        var bones = SyntheticBh3Builder.BoneNode(
            SyntheticBh3Builder.BoneRecord("spine", 0, 1, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f)),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("leaf", 3, 2, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, -3f)),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("heel", 3, 3, new Quaternion(1f, 0f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f)))));
        var bytes = SyntheticBh3Builder.Model(GoldenMesh(), bones);

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "bone_coverage_incomplete");
        Assert.Contains("1 to 3", exception.Message);
    }

    [Fact]
    public void IndexBeyondVertexCount_FailsIndexOutOfRange()
    {
        var indices = GoldenIndices.ToArray();
        indices[2] = 99;
        var bytes = SyntheticBh3Builder.Model(GoldenMesh(indices: indices), GoldenRootBoneNodes());

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "index_out_of_range");
        Assert.Equal(SyntheticBh3Builder.IndexChunkId, exception.ChunkId);
        Assert.Contains("99", exception.Message);
    }

    [Fact]
    public void TrailingIndicesWithoutFullTriangle_FailsIndexCountNotTriangleMultiple()
    {
        var indices = GoldenIndices.Append((ushort)3).ToArray();
        var bytes = SyntheticBh3Builder.Model(GoldenMesh(indices: indices), GoldenRootBoneNodes());

        AssertClassified<BigHugeGamesMalformedException>(bytes, "index_count_not_triangle_multiple");
    }

    [Fact]
    public void TwoMeshBonePairs_FailsUnsupportedMultiPartRootWithoutPartialImport()
    {
        var secondPairNormals = new[]
        {
            new Vector3(0f, 0f, -1f),
            new Vector3(-0.6f, 0.8f, 0f),
            new Vector3(0.5f, 0.5f, 0.5f),
        };
        var secondPairUvs = new[] { new Vector2(0.25f, 0.5f), new Vector2(0.5f, 0.75f), new Vector2(1f, 0.125f) };
        var secondMesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(new[]
            {
                new Vector4(17.5f, -18.25f, 19f, 1f),
                new Vector4(20.5f, 21f, -22.5f, 1f),
                new Vector4(-23f, 24.5f, 25.25f, 1f),
            }),
            SyntheticBh3Builder.NormalsChunk(secondPairNormals),
            SyntheticBh3Builder.UvChunk(secondPairUvs),
            SyntheticBh3Builder.IndexChunk((ushort)0, (ushort)1, (ushort)0));
        var bytes = SyntheticBh3Builder.Model(
            GoldenMesh(),
            GoldenRootBoneNodes(),
            secondMesh,
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("second", 0, 3, new Quaternion(0f, 1f, 0f, 0f), new Vector3(7f, 8f, 9f))));

        // The read throws instead of importing the first pair as a partial
        // single-pair model, so no mesh and no bone is returned.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => Bh3File.Read(bytes, "synthetic/two-pair.bh3"));
        Assert.Equal("multi_part_root", exception.Reason);
        Assert.Equal(SyntheticBh3Builder.RootChunkId, exception.ChunkId);
        Assert.Equal(0L, exception.ChunkOffset);
        Assert.Equal("/0", exception.ChunkPath);
        Assert.Equal("synthetic/two-pair.bh3", exception.FilePath);
    }

    [Fact]
    public void UnknownChunkInsideMesh_IsSkippedAndReportedWithIdSizeAndPath()
    {
        var unknown = SyntheticBh3Builder.Chunk(9, new byte[] { 1, 2, 3 });
        var mesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(GoldenPositions),
            SyntheticBh3Builder.NormalsChunk(GoldenNormals),
            SyntheticBh3Builder.UvChunk(GoldenUvs),
            SyntheticBh3Builder.IndexChunk(GoldenIndices),
            unknown);
        var bytes = SyntheticBh3Builder.Model(mesh, GoldenRootBoneNodes());

        var file = Bh3File.Read(bytes, GoldenPath);

        // Offset 328: root header 8, mesh header 8, positions 108, normals
        // 108, uvs 60, indices 36. Size 11: the 8-byte header plus the
        // 3-byte payload.
        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("unknown_chunk_skipped", diagnostic.Reason);
        Assert.Equal(9, diagnostic.ChunkId);
        Assert.Equal(11L, diagnostic.ChunkSize);
        Assert.Equal(328L, diagnostic.ChunkOffset);
        Assert.Equal("/0/1[0]/9[4]", diagnostic.ChunkPath);

        var meshChunk = file.RootChunk.Children[0];
        Assert.Equal(5, meshChunk.Children.Count);
        Assert.True(meshChunk.Children[4].Skipped);
        Assert.Empty(meshChunk.Children[4].Children);
        Assert.Equal(11, meshChunk.Children[4].Size);

        // The mesh still imports fully; the outcome is imported with diagnostics.
        Assert.Equal(6, file.Mesh.VertexCount);
        Assert.Equal(GoldenNormals, file.Mesh.Normals.ToArray());
    }

    [Fact]
    public void MeshMissingIndexChunk_FailsMeshChildrenInvalid()
    {
        var mesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(GoldenPositions),
            SyntheticBh3Builder.NormalsChunk(GoldenNormals),
            SyntheticBh3Builder.UvChunk(GoldenUvs));
        var bytes = SyntheticBh3Builder.Model(mesh, GoldenRootBoneNodes());

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "mesh_children_invalid");
        Assert.Equal(SyntheticBh3Builder.MeshChunkId, exception.ChunkId);
        Assert.Equal("/0/1[0]", exception.ChunkPath);
    }

    private static byte[] BuildGoldenFile()
    {
        return SyntheticBh3Builder.Model(GoldenMesh(), GoldenRootBoneNodes());
    }

    private static Bh3File ReadGolden()
    {
        return Bh3File.Read(BuildGoldenFile(), GoldenPath);
    }

    private static byte[] GoldenMesh(Vector4[]? positions = null, ushort[]? indices = null)
    {
        var normals = GoldenNormals;
        var uvs = GoldenUvs;
        if (positions is not null)
        {
            normals = GoldenNormals.Take(positions.Length).ToArray();
            uvs = GoldenUvs.Take(positions.Length).ToArray();
        }

        return SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(positions ?? GoldenPositions),
            SyntheticBh3Builder.NormalsChunk(normals),
            SyntheticBh3Builder.UvChunk(uvs),
            SyntheticBh3Builder.IndexChunk(indices ?? GoldenIndices));
    }

    private static byte[] GoldenRootBoneNodes()
    {
        // Preorder: spine, then under it the zero-vertex hierarchy node leaf,
        // then its carrier child also named leaf, then the second spine child
        // heel. The ranges partition the six vertices exactly.
        return SyntheticBh3Builder.BoneNode(
            SyntheticBh3Builder.BoneRecord("spine", 0, 2, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f)),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("leaf", 2, 0, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, -3f)),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("leaf", 2, 2, new Quaternion(0.25f, -0.5f, 0.125f, 1f), new Vector3(4f, -5f, 6f)))),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("heel", 4, 2, new Quaternion(1f, 0f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f))));
    }

    private static T AssertClassified<T>(byte[] bytes, string reason)
        where T : BigHugeGamesChunkException
    {
        var exception = Assert.Throws<T>(() => Bh3File.Read(bytes, GoldenPath));
        Assert.Equal(reason, exception.Reason);
        return exception;
    }
}
