using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Ron;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Topology validation tests over wholly synthetic in-memory BHA and BH3
/// fixtures; no installed game file participates. Every fixture's parsed
/// child-count sequence is pinned against hand-written literals, and the
/// expected mismatch numbers (both counts, first differing preorder index)
/// are separate literals, never derived from the validator.
/// </summary>
public sealed class RonTopologyValidatorTests
{
    private const string ClipPath = "synthetic/clip.bha";
    private const string ModelPath = "synthetic/model.bh3";

    // Hand-written preorder child-count shapes. The six-track shape is
    // 0 -> {1, 4}, 1 -> {2, 3}, 4 -> {5}; the others are smaller variants
    // whose first difference sits at the root or one level below it.
    private static readonly int[] SixChildCounts = { 2, 2, 0, 0, 1, 0 };
    private static readonly int[] ThreeChildCounts = { 2, 0, 0 };
    private static readonly int[] SingleChildCount = { 0 };
    private static readonly int[] SplitRootShape = { 2, 1, 0, 0 };
    private static readonly int[] SingleRootShape = { 1, 2, 0, 0 };
    private static readonly int[] ChainShape = { 1, 1, 1, 0 };

    // Vertex ranges partitioning the six mesh vertices exactly; zero-count
    // bones are hierarchy nodes that claim no coverage.
    private static readonly (int Start, int Count)[] SixRanges = { (0, 2), (2, 0), (2, 2), (4, 0), (4, 0), (4, 2) };
    private static readonly (int Start, int Count)[] SingleRootRanges = { (0, 2), (2, 0), (2, 2), (4, 2) };
    private static readonly (int Start, int Count)[] ChainRanges = { (0, 2), (2, 2), (4, 0), (4, 2) };
    private static readonly (int Start, int Count)[] SingleRange = { (0, 6) };

    // Repeated labels: the corpus carries duplicate bone names, so any
    // name-based match would be ambiguous and only the preorder index can
    // bind.
    private static readonly string[] SixNames = { "delbowright", "delbowright", "spine", "spine", "heel", "delbowright" };
    private static readonly string[] SameName = { "delbowright", "delbowright", "delbowright", "delbowright", "delbowright", "delbowright" };
    private static readonly string[] FourNames = { "alpha", "beta", "gamma", "delta" };
    private static readonly string[] SingleName = { "only" };

    [Fact]
    public void EqualTrees_ValidateWithoutOutput()
    {
        var clip = BhaFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3File.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        AssertChildCounts(clip, SixChildCounts);
        AssertChildCounts(model, SixChildCounts);
        Assert.Equal(SixNames, model.Bones.Select(bone => bone.Name).ToArray());

        RonTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void DuplicateBoneNames_NeverCompared()
    {
        var clip = BhaFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3File.Read(ModelBytes(SixChildCounts, SameName, SixRanges), ModelPath);

        // Fixture guard: every bone carries the same label, so a name-based
        // match cannot disambiguate anything and only the preorder index
        // topology can validate.
        Assert.Single(model.Bones.Select(bone => bone.Name).Distinct());

        RonTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void SingleNodeTrees_Validate()
    {
        var clip = BhaFile.Read(ClipBytes(SingleChildCount), ClipPath);
        var model = Bh3File.Read(ModelBytes(SingleChildCount, SingleName, SingleRange), ModelPath);

        AssertChildCounts(clip, SingleChildCount);
        AssertChildCounts(model, SingleChildCount);

        RonTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void CountMismatchWithEarlierChildCountDifference_FailsAtFirstDifferingIndex()
    {
        // Three tracks against six bones: the shared indices diverge at
        // index 1 (0 child tracks against 2 child bones) before either tree
        // ends, so the reported index is that real difference, not the first
        // absent index 3.
        var clip = BhaFile.Read(ClipBytes(ThreeChildCounts), ClipPath);
        var model = Bh3File.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonTopologyValidator.Validate(clip, model));
        Assert.Equal(RonTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 1 carries 0 child tracks", exception.Message);
        Assert.Contains("bone 1 carries 2 child bones", exception.Message);
        Assert.Contains("first differing preorder index", exception.Message);
        Assert.Contains("track count 3", exception.Message);
        Assert.Contains("bone count 6", exception.Message);
        Assert.Contains("not bound", exception.Message);
        Assert.Equal(ClipPath, exception.FilePath);
    }

    [Fact]
    public void CountMismatchDivergingAtRoot_FailsAtFirstDifferingIndex()
    {
        // One bone against six tracks: the roots already disagree (0 child
        // bones against 2 child tracks), so index 0 is reported with both
        // totals.
        var clip = BhaFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3File.Read(ModelBytes(SingleChildCount, SingleName, SingleRange), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonTopologyValidator.Validate(clip, model));
        Assert.Equal(RonTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 0 carries 2 child tracks", exception.Message);
        Assert.Contains("bone 0 carries 0 child bones", exception.Message);
        Assert.Contains("first differing preorder index", exception.Message);
        Assert.Contains("track count 6", exception.Message);
        Assert.Contains("bone count 1", exception.Message);
        Assert.Contains("not bound", exception.Message);
    }

    [Fact]
    public void EqualCountDifferentShapeAtRoot_FailsWithFirstDifferingIndex()
    {
        var clip = BhaFile.Read(ClipBytes(SplitRootShape), ClipPath);
        var model = Bh3File.Read(ModelBytes(SingleRootShape, FourNames, SingleRootRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonTopologyValidator.Validate(clip, model));
        Assert.Equal(RonTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 0 carries 2 child tracks", exception.Message);
        Assert.Contains("bone 0 carries 1 child bones", exception.Message);
        Assert.Contains("first differing preorder index", exception.Message);
        Assert.Contains("track count 4", exception.Message);
        Assert.Contains("bone count 4", exception.Message);
    }

    [Fact]
    public void EqualCountDifferentShapeBelowRoot_FailsWithFirstDifferingIndex()
    {
        var clip = BhaFile.Read(ClipBytes(SingleRootShape), ClipPath);
        var model = Bh3File.Read(ModelBytes(ChainShape, FourNames, ChainRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonTopologyValidator.Validate(clip, model));
        Assert.Equal(RonTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 1 carries 2 child tracks", exception.Message);
        Assert.Contains("bone 1 carries 1 child bones", exception.Message);
        Assert.Contains("first differing preorder index", exception.Message);
        Assert.Contains("track count 4", exception.Message);
        Assert.Contains("bone count 4", exception.Message);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        var clip = BhaFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3File.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        Assert.Throws<ArgumentNullException>(() => RonTopologyValidator.Validate(null!, model));
        Assert.Throws<ArgumentNullException>(() => RonTopologyValidator.Validate(clip, null!));
    }

    [Fact]
    public void FixtureBuilders_ParseToPinnedChildCountSequences()
    {
        AssertChildCounts(BhaFile.Read(ClipBytes(SixChildCounts), ClipPath), SixChildCounts);
        AssertChildCounts(BhaFile.Read(ClipBytes(ThreeChildCounts), ClipPath), ThreeChildCounts);
        AssertChildCounts(BhaFile.Read(ClipBytes(SingleChildCount), ClipPath), SingleChildCount);
        AssertChildCounts(BhaFile.Read(ClipBytes(SplitRootShape), ClipPath), SplitRootShape);
        AssertChildCounts(BhaFile.Read(ClipBytes(SingleRootShape), ClipPath), SingleRootShape);
        AssertChildCounts(Bh3File.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath), SixChildCounts);
        AssertChildCounts(Bh3File.Read(ModelBytes(SingleChildCount, SingleName, SingleRange), ModelPath), SingleChildCount);
        AssertChildCounts(Bh3File.Read(ModelBytes(SingleRootShape, FourNames, SingleRootRanges), ModelPath), SingleRootShape);
        AssertChildCounts(Bh3File.Read(ModelBytes(ChainShape, FourNames, ChainRanges), ModelPath), ChainShape);
    }

    private static void AssertChildCounts(BhaFile clip, int[] expected)
        => Assert.Equal(expected, clip.Tracks.Select(track => track.ChildIndices.Count).ToArray());

    private static void AssertChildCounts(Bh3File model, int[] expected)
        => Assert.Equal(expected, model.Bones.Select(bone => bone.ChildIndices.Count).ToArray());

    // Every track carries one 1.0 s key, so every track key sum is 1.0 and
    // the BHA root timeline check passes for any shape.
    private static byte[] ClipBytes(int[] childCounts)
        => SyntheticBha.Clip(TrackNodes(childCounts, 0));

    private static byte[] TrackNodes(int[] childCounts, int index)
    {
        var children = new byte[childCounts[index] + 1][];
        children[0] = SyntheticBha.Keys(SyntheticBha.Key(1f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f)));
        int next = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            children[i + 1] = TrackNodes(childCounts, next);
            next += SubtreeSize(childCounts, next);
        }

        return SyntheticBha.Track(children);
    }

    // The range literals of every BH3 fixture partition exactly these six
    // mesh vertices.
    private static byte[] ModelBytes(int[] childCounts, string[] names, (int Start, int Count)[] ranges)
        => SyntheticBh3Builder.Model(Mesh(6), BoneNodes(childCounts, names, ranges, 0));

    private static byte[] BoneNodes(int[] childCounts, string[] names, (int Start, int Count)[] ranges, int index)
    {
        var children = new byte[childCounts[index] + 1][];
        children[0] = SyntheticBh3Builder.BoneRecord(
            names[index],
            ranges[index].Start,
            ranges[index].Count,
            new Quaternion(0f, 0f, 0f, 1f),
            new Vector3(0f, 0f, 1f));
        int next = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            children[i + 1] = BoneNodes(childCounts, names, ranges, next);
            next += SubtreeSize(childCounts, next);
        }

        return SyntheticBh3Builder.BoneNode(children);
    }

    private static int SubtreeSize(int[] childCounts, int index)
    {
        int size = 1;
        int child = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            int childSize = SubtreeSize(childCounts, child);
            size += childSize;
            child += childSize;
        }

        return size;
    }

    private static byte[] Mesh(int vertexCount)
    {
        var positions = new Vector4[vertexCount];
        var normals = new Vector3[vertexCount];
        var textureCoordinates = new Vector2[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            positions[i] = new Vector4(i + 0.5f, -i - 1.5f, (2 * i) - 3f, 1f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - (i * 0.125f));
        }

        return SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(positions),
            SyntheticBh3Builder.NormalsChunk(normals),
            SyntheticBh3Builder.UvChunk(textureCoordinates),
            SyntheticBh3Builder.IndexChunk(0, 1, 2, 0, 2, 1));
    }

    /// <summary>
    /// Writes synthetic BHA byte images entirely in memory: chunk framing and
    /// track trees. Expected values in the tests are separate hand-written
    /// literals, never derived from this builder or from the reader.
    /// </summary>
    private static class SyntheticBha
    {
        public const ushort RootChunkId = 0;
        public const ushort KeysChunkId = 7;
        public const ushort TrackChunkId = 8;

        public static byte[] Concat(params byte[][] parts)
        {
            var length = 0;
            foreach (var part in parts)
            {
                length += part.Length;
            }

            var bytes = new byte[length];
            var cursor = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, bytes, cursor, part.Length);
                cursor += part.Length;
            }

            return bytes;
        }

        /// <summary>u32 size including the 8-byte header, u16 id, u16 declared child count.</summary>
        public static byte[] Chunk(ushort id, byte[] payload, params byte[][] children)
        {
            var bodyLength = payload.Length;
            foreach (var child in children)
            {
                bodyLength += child.Length;
            }

            var bytes = new byte[8 + bodyLength];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)children.Length);
            Buffer.BlockCopy(payload, 0, bytes, 8, payload.Length);
            var cursor = 8 + payload.Length;
            foreach (var child in children)
            {
                Buffer.BlockCopy(child, 0, bytes, cursor, child.Length);
                cursor += child.Length;
            }

            return bytes;
        }

        public static byte[] U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes;
        }

        public static byte[] F32(float value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            return bytes;
        }

        /// <summary>One 36-byte key record: f32 time, quaternion x y z w, translation x y z, and an f32 repeating quaternion x.</summary>
        public static byte[] Key(float time, Quaternion rotation, Vector3 translation)
        {
            return Concat(
                F32(time),
                F32(rotation.X),
                F32(rotation.Y),
                F32(rotation.Z),
                F32(rotation.W),
                F32(translation.X),
                F32(translation.Y),
                F32(translation.Z),
                F32(rotation.X));
        }

        /// <summary>Chunk 7: i32 declared key count, then the key records.</summary>
        public static byte[] Keys(params byte[][] records)
            => Chunk(KeysChunkId, Concat(U32((uint)records.Length), Concat(records)));

        /// <summary>Chunk 8 track: empty payload over the keys chunk first, then child tracks.</summary>
        public static byte[] Track(params byte[][] children) => Chunk(TrackChunkId, Array.Empty<byte>(), children);

        /// <summary>Chunk 0 root: empty payload over the root track trees.</summary>
        public static byte[] Clip(params byte[][] rootChildren) => Chunk(RootChunkId, Array.Empty<byte>(), rootChildren);
    }
}
