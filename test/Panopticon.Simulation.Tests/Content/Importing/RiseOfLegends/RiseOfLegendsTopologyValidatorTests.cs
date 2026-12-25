using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Topology validation tests over wholly synthetic in-memory BHA and BH3
/// fixtures; no installed game file participates. Every fixture's parsed
/// parent-index sequence is pinned against hand-written literals, and the
/// expected mismatch numbers (both counts, first differing preorder index,
/// both parent indices) are separate literals, never derived from the
/// validator.
/// </summary>
public sealed class RiseOfLegendsTopologyValidatorTests
{
    private const string ClipPath = "synthetic/clip.bha-legends";
    private const string ModelPath = "synthetic/model.bh3-legends";

    // Hand-written preorder child-count shapes with the parent sequences they
    // imply. The six-node shape is 0 -> {1, 4}, 1 -> {2, 3}, 4 -> {5}; the
    // others are smaller variants whose first difference sits at the root's
    // children or one level below.
    private static readonly int[] SixChildCounts = { 2, 2, 0, 0, 1, 0 };
    private static readonly int[] ThreeChainChildCounts = { 1, 1, 0 };
    private static readonly int[] FourBranchChildCounts = { 2, 0, 1, 0 };
    private static readonly int[] SingleChildCount = { 0 };

    private static readonly int[] SixParentIndices = { -1, 0, 1, 1, 0, 4 };
    private static readonly int[] ThreeChainParentIndices = { -1, 0, 1 };
    private static readonly int[] FourBranchParentIndices = { -1, 0, 0, 2 };
    private static readonly int[] SingleParentIndex = { -1 };

    // Vertex ranges partitioning the six mesh vertices exactly; zero-count
    // bones are hierarchy nodes that claim no coverage.
    private static readonly (int Start, int Count)[] SixRanges = { (0, 2), (2, 0), (2, 2), (4, 0), (4, 0), (4, 2) };
    private static readonly (int Start, int Count)[] ThreeChainRanges = { (0, 2), (2, 2), (4, 2) };
    private static readonly (int Start, int Count)[] FourBranchRanges = { (0, 2), (2, 2), (4, 1), (5, 1) };
    private static readonly (int Start, int Count)[] SingleRange = { (0, 6) };

    // Repeated labels: the corpus carries duplicate bone names, so any
    // name-based topology comparison would be meaningless; only the preorder
    // parent sequence can validate.
    private static readonly string[] SixNames = { "root$$$", "arm", "hand", "hand", "leg", "arm" };
    private static readonly string[] SameName = { "root$$$", "root$$$", "root$$$", "root$$$", "root$$$", "root$$$" };
    private static readonly string[] FourNames = { "root$$$", "alpha", "beta", "gamma" };
    private static readonly string[] SingleName = { "only" };

    [Fact]
    public void EqualTrees_ValidateWithoutOutput()
    {
        var clip = BhaLegendsFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        AssertParentSequences(clip, SixParentIndices);
        AssertParentSequences(model, SixParentIndices);
        Assert.Equal(SixNames, model.Bones.Select(bone => bone.Name).ToArray());

        RiseOfLegendsTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void DuplicateBoneNames_NeverCompared()
    {
        var clip = BhaLegendsFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(SixChildCounts, SameName, SixRanges), ModelPath);

        // Fixture guard: every bone carries the same label, so a name-based
        // topology comparison cannot distinguish anything and only the
        // preorder parent sequence can validate.
        Assert.Single(model.Bones.Select(bone => bone.Name).Distinct());

        RiseOfLegendsTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void SingleNodeTrees_Validate()
    {
        var clip = BhaLegendsFile.Read(ClipBytes(SingleChildCount), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(SingleChildCount, SingleName, SingleRange), ModelPath);

        AssertParentSequences(clip, SingleParentIndex);
        AssertParentSequences(model, SingleParentIndex);

        RiseOfLegendsTopologyValidator.Validate(clip, model);
    }

    [Fact]
    public void ParentSequenceMismatch_FailsAtFirstDifferingIndex()
    {
        // A chain of four tracks (parents -1, 0, 1, 2) against a branching
        // model of four bones (parents -1, 0, 0, 2): index 2 carries parent
        // track 1 versus parent bone 0, so that real difference is reported
        // with both totals rather than a count fallback.
        var clip = BhaLegendsFile.Read(ClipBytes(ChainOfFourChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(FourBranchChildCounts, FourNames, FourBranchRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsTopologyValidator.Validate(clip, model));
        Assert.Equal(RiseOfLegendsTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 2 carries parent index 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone 2 carries parent index 0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("first differing preorder index", exception.Message, StringComparison.Ordinal);
        Assert.Contains("track count 4", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone count 4", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not bound", exception.Message, StringComparison.Ordinal);
        Assert.Equal(ClipPath, exception.FilePath);
    }

    [Fact]
    public void CountMismatchWithEarlierParentDifference_FailsAtFirstDifferingIndex()
    {
        // Three chain tracks (parents -1, 0, 1) against four branching bones
        // (parents -1, 0, 0, 1): index 2 diverges (track parent 1 versus bone
        // parent 0) before either tree ends, so the reported index is that
        // real difference, not the first absent index 3.
        var clip = BhaLegendsFile.Read(ClipBytes(ThreeChainChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(FourBranchChildCounts, FourNames, FourBranchRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsTopologyValidator.Validate(clip, model));
        Assert.Equal(RiseOfLegendsTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track 2 carries parent index 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone 2 carries parent index 0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("first differing preorder index", exception.Message, StringComparison.Ordinal);
        Assert.Contains("track count 3", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone count 4", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not bound", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CountMismatchWithIdenticalPrefix_FailsAtFirstAbsentIndex()
    {
        // Three chain tracks against six bones of the same chain prefix
        // (parents -1, 0, 1 shared, bones 3 to 5 beyond): the shared parents
        // agree, so the first difference is the first absent preorder
        // index 3.
        var clip = BhaLegendsFile.Read(ClipBytes(ThreeChainChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsTopologyValidator.Validate(clip, model));
        Assert.Equal(RiseOfLegendsTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("track count 3", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone count 6", exception.Message, StringComparison.Ordinal);
        Assert.Contains("first absent preorder index 3", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not bound", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        var clip = BhaLegendsFile.Read(ClipBytes(SixChildCounts), ClipPath);
        var model = Bh3LegendsFile.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath);

        Assert.Throws<ArgumentNullException>(() => RiseOfLegendsTopologyValidator.Validate(null!, model));
        Assert.Throws<ArgumentNullException>(() => RiseOfLegendsTopologyValidator.Validate(clip, null!));
    }

    [Fact]
    public void FixtureBuilders_ParseToPinnedParentSequences()
    {
        AssertParentSequences(BhaLegendsFile.Read(ClipBytes(SixChildCounts), ClipPath), SixParentIndices);
        AssertParentSequences(BhaLegendsFile.Read(ClipBytes(ThreeChainChildCounts), ClipPath), ThreeChainParentIndices);
        AssertParentSequences(BhaLegendsFile.Read(ClipBytes(ChainOfFourChildCounts), ClipPath), ChainOfFourParentIndices);
        AssertParentSequences(BhaLegendsFile.Read(ClipBytes(SingleChildCount), ClipPath), SingleParentIndex);
        AssertParentSequences(Bh3LegendsFile.Read(ModelBytes(SixChildCounts, SixNames, SixRanges), ModelPath), SixParentIndices);
        AssertParentSequences(Bh3LegendsFile.Read(ModelBytes(FourBranchChildCounts, FourNames, FourBranchRanges), ModelPath), FourBranchParentIndices);
        AssertParentSequences(Bh3LegendsFile.Read(ModelBytes(SingleChildCount, SingleName, SingleRange), ModelPath), SingleParentIndex);
    }

    private static void AssertParentSequences(BhaLegendsFile clip, int[] expected)
        => Assert.Equal(expected, clip.Tracks.Select(track => track.ParentIndex).ToArray());

    private static void AssertParentSequences(Bh3LegendsFile model, int[] expected)
        => Assert.Equal(expected, model.Bones.Select(bone => bone.ParentIndex).ToArray());

    private static readonly int[] ChainOfFourChildCounts = { 1, 1, 1, 0 };
    private static readonly int[] ChainOfFourParentIndices = { -1, 0, 1, 2 };

    // Every track carries one 1.0 s key with scale 1.25, so every track key
    // sum is 1.0 and the BHA root timeline check passes for any shape.
    private static byte[] ClipBytes(int[] childCounts)
        => SyntheticBhaLegendsBuilder.Clip(TrackNodes(childCounts, 0));

    private static byte[] TrackNodes(int[] childCounts, int index)
    {
        var children = new byte[childCounts[index] + 1][];
        children[0] = SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(
            1f,
            new Quaternion(0f, 0f, 0f, 1f),
            new Vector3(1f, 2f, 3f),
            1.25f));
        int next = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            children[i + 1] = TrackNodes(childCounts, next);
            next += SubtreeSize(childCounts, next);
        }

        return SyntheticBhaLegendsBuilder.Track(children);
    }

    // The range literals of every BH3 fixture partition exactly these six
    // mesh vertices.
    private static byte[] ModelBytes(int[] childCounts, string[] names, (int Start, int Count)[] ranges)
        => SyntheticBh3LegendsBuilder.Model(Mesh(6), BoneNodes(childCounts, names, ranges, 0));

    private static byte[] BoneNodes(int[] childCounts, string[] names, (int Start, int Count)[] ranges, int index)
    {
        var children = new byte[childCounts[index] + 1][];
        children[0] = SyntheticBh3LegendsBuilder.BoneRecord(
            names[index],
            ranges[index].Start,
            ranges[index].Count,
            new Quaternion(0f, 0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
            1f,
            0);
        int next = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            children[i + 1] = BoneNodes(childCounts, names, ranges, next);
            next += SubtreeSize(childCounts, next);
        }

        return SyntheticBh3LegendsBuilder.BoneNode(children);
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

    private static byte[] Mesh(int skinEntryCount)
    {
        var positions = new Vector3[skinEntryCount];
        var normals = new Vector3[skinEntryCount];
        var textureCoordinates = new Vector2[skinEntryCount];
        for (int i = 0; i < skinEntryCount; i++)
        {
            positions[i] = new Vector3(i + 0.5f, -i - 1.5f, (2 * i) - 3f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - (i * 0.125f));
        }

        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(positions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(textureCoordinates),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0, 2, 1));
    }
}
