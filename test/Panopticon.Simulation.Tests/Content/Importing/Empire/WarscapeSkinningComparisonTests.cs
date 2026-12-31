using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.Pack;
using Panopticon.Tools.TestHarness;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Synthetic, hand-computed checks of the shared skinning helper. Need no install.</summary>
public sealed class WarscapeSkinningComparisonTests
{
    private const float Tolerance = 1e-5f;

    [Fact]
    public void DisagreeingStoredPositionsGiveASingleBindErrorAndNoFourInfluenceError()
    {
        // Source z=1 is engine (1,0,0); source z=3 is engine (3,0,0). Joint 1 is translated by (0,1,0).
        var influences = new[] { Influence(0, new Vector3(0f, 0f, 1f), 0.5f), Influence(1, new Vector3(0f, 0f, 3f), 0.5f) };
        Matrix4x4[] world = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0f, 1f, 0f)];

        // Truth: 0.5 * (1,0,0) + 0.5 * ((3,0,0) + (0,1,0)) = (2, 0.5, 0).
        Vector3 truth = WarscapeSkinningComparison.Full(influences, world);
        AssertNear(new Vector3(2f, 0.5f, 0f), truth);

        // One bind position at the origin: 0.5 * (0,0,0) + 0.5 * (0,1,0) = (0,0.5,0). The error is 2 m.
        Vector3 single = WarscapeSkinningComparison.SingleBind(influences, Vector3.Zero, world);
        AssertNear(new Vector3(0f, 0.5f, 0f), single);
        Assert.True(MathF.Abs(Vector3.Distance(single, truth) - 2f) < Tolerance, "single-bind error should be 2 m");

        // Both joints are kept with their own positions, so the four-influence result is the truth.
        var kept = WarscapeSkinningComparison.KeptJoints("synthetic", "part", 0, influences, 2);
        AssertNear(truth, WarscapeSkinningComparison.Four(influences, world, kept));
    }

    [Fact]
    public void FiveAgreeingInfluencesGiveNoSingleBindErrorAndTheHandComputedFourInfluenceDrop()
    {
        // Every influence stores engine position (1,0,0). Joint j is translated by (j,0,0). Weights sum to 1.
        float[] weights = [0.3f, 0.25f, 0.2f, 0.15f, 0.1f];
        var influences = weights.Select((weight, joint) => Influence((uint)joint, new Vector3(0f, 0f, 1f), weight)).ToArray();
        Matrix4x4[] world = Enumerable.Range(0, 5).Select(joint => Matrix4x4.CreateTranslation(joint, 0f, 0f)).ToArray();

        // Truth: sum of w_j * (1 + j) = 1 + 1.5 = 2.5.
        Vector3 truth = WarscapeSkinningComparison.Full(influences, world);
        AssertNear(new Vector3(2.5f, 0f, 0f), truth);

        // Agreeing positions: the single bind position reproduces the truth exactly.
        AssertNear(truth, WarscapeSkinningComparison.SingleBind(influences, new Vector3(1f, 0f, 0f), world));

        // The smallest weight (joint 4, 0.1) is dropped. Kept weights renormalise by 0.9:
        // (0.3*1 + 0.25*2 + 0.2*3 + 0.15*4) / 0.9 = 2.0 / 0.9 = 2.222222.
        var kept = WarscapeSkinningComparison.KeptJoints("synthetic", "part", 0, influences, 8);
        Assert.Equal(new uint[] { 0, 1, 2, 3 }, kept.OrderBy(joint => joint).ToArray());
        Vector3 four = WarscapeSkinningComparison.Four(influences, world, kept);
        AssertNear(new Vector3(2f + 2f / 9f, 0f, 0f), four);
        Assert.True(MathF.Abs(Vector3.Distance(truth, four) - 0.277778f) < 1e-5f, "four-influence drop should be 0.277778 m");
    }

    [Fact]
    public void CurrentPathBlendsTheImporterSlotsThroughTheSkinMatrices()
    {
        // Bind (1,2,3). Slot 0 (weight 0.25) uses skin (1,0,0); slot 1 (weight 0.75) uses skin (0,-1,0).
        var vertex = new ImportedVertex(new Vector3(1f, 2f, 3f), Vector3.UnitZ, boneIndex0: 0, boneIndex1: 1, boneWeight0: 0.25f, boneWeight1: 0.75f);
        Matrix4x4[] skin = [Matrix4x4.CreateTranslation(1f, 0f, 0f), Matrix4x4.CreateTranslation(0f, -1f, 0f)];

        // 0.25 * (2,2,3) + 0.75 * (1,1,3) = (1.25, 1.25, 3).
        AssertNear(new Vector3(1.25f, 1.25f, 3f), WarscapeSkinningComparison.Current(vertex, skin));
    }

    private static WarscapeWeightedInfluence Influence(uint joint, Vector3 position, float weight)
    {
        return new WarscapeWeightedInfluence(joint, position, Vector3.UnitZ, weight);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) < Tolerance, $"expected {expected}, measured {actual}");
    }
}
