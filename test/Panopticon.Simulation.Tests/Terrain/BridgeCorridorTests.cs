#nullable enable

using System;
using System.Numerics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Unit coverage for the generated-bridge corridor: pose weight inside, along the toes,
/// across the lateral band and for multi-sample vehicles, plus constructor validation
/// and the TerrainLogic registration surface (maximum weight over corridors, cleared
/// with the roadway surfaces).
/// </summary>
public sealed class BridgeCorridorTests
{
    private const double Tolerance = 1e-5;

    private static BridgeRoute Route => new(new Vector2(0f, 0f), new Vector2(0f, 100f));

    private static BridgeCorridor CreateCorridor(double blendDistance = 30)
    {
        return new BridgeCorridor(Route, -40, 40, -200, 200, blendDistance);
    }

    [Fact]
    public void PoseWeight_InsideCorridorIsOne()
    {
        var corridor = CreateCorridor();

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 0f)]));
        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 150f)]));
        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, -150f)]));
        Assert.Equal(1f, corridor.PoseWeight([new Vector2(39.9f, 100f)]));
    }

    [Fact]
    public void PoseWeight_BlendsPastEndToe()
    {
        var corridor = CreateCorridor();

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 200f)]));
        Assert.Equal(0.5, (double)corridor.PoseWeight([new Vector2(0f, 215f)]), Tolerance);
        Assert.Equal(0f, corridor.PoseWeight([new Vector2(0f, 230f)]));
        Assert.Equal(0f, corridor.PoseWeight([new Vector2(0f, 240f)]));
    }

    [Fact]
    public void PoseWeight_BlendsBeforeStartToe()
    {
        var corridor = CreateCorridor();

        Assert.Equal(0.5, (double)corridor.PoseWeight([new Vector2(0f, -215f)]), Tolerance);
        Assert.Equal(0f, corridor.PoseWeight([new Vector2(0f, -230f)]));
    }

    [Fact]
    public void PoseWeight_BlendsAcrossLateralBand()
    {
        var corridor = CreateCorridor();

        Assert.Equal(0.925926, (double)corridor.PoseWeight([new Vector2(45f, 100f)]), Tolerance);
        Assert.Equal(0f, corridor.PoseWeight([new Vector2(70f, 100f)]));
    }

    [Fact]
    public void PoseWeight_MultipliesAlongAndAcrossFalloff()
    {
        var corridor = CreateCorridor();

        Assert.Equal(0.462963, (double)corridor.PoseWeight([new Vector2(45f, 215f)]), Tolerance);
    }

    [Fact]
    public void PoseWeight_MultipleSamples()
    {
        var corridor = CreateCorridor();

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 240f), new Vector2(5f, 100f)]));
        // The lateral extent [0, 45] still overlaps the band, so only the along gap of 15 counts.
        Assert.Equal(0.5, (double)corridor.PoseWeight([new Vector2(0f, 215f), new Vector2(45f, 215f)]), Tolerance);
        // The nearest sample decides the along falloff.
        Assert.Equal(0.5, (double)corridor.PoseWeight([new Vector2(0f, 215f), new Vector2(0f, 230f)]), Tolerance);
    }

    [Fact]
    public void PoseWeight_LateralExitIsContinuous()
    {
        var corridor = CreateCorridor();

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(39.9f, 100f), new Vector2(54.3f, 100f)]));
        Assert.Equal(1f, corridor.PoseWeight([new Vector2(40f, 100f), new Vector2(54.3f, 100f)]));
        Assert.Equal(0.999175, (double)corridor.PoseWeight([new Vector2(40.5f, 100f), new Vector2(54.3f, 100f)]), Tolerance);
        Assert.Equal(0.925926, (double)corridor.PoseWeight([new Vector2(45f, 100f), new Vector2(47f, 100f)]), Tolerance);
    }

    [Fact]
    public void PoseWeight_LateralExitOtherSideIsContinuous()
    {
        var corridor = CreateCorridor();

        Assert.Equal(0.996741, (double)corridor.PoseWeight([new Vector2(-45f, 100f), new Vector2(-41f, 100f)]), Tolerance);
    }

    [Fact]
    public void PoseWeight_StraddleWithoutSampleInsideIsOne()
    {
        var corridor = CreateCorridor();

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 100f), new Vector2(45f, 100f)]));
    }

    [Fact]
    public void PoseWeight_EmptySpanIsZero()
    {
        var corridor = CreateCorridor();

        Assert.Equal(0f, corridor.PoseWeight(ReadOnlySpan<Vector2>.Empty));
    }

    [Fact]
    public void PoseWeight_ZeroBlendDistanceIsStep()
    {
        var corridor = CreateCorridor(0);

        Assert.Equal(1f, corridor.PoseWeight([new Vector2(0f, 0f)]));
        Assert.Equal(0f, corridor.PoseWeight([new Vector2(0f, 201f)]));
    }

    [Fact]
    public void Constructor_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BridgeCorridor(Route, 41, 40, -200, 200, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BridgeCorridor(Route, -40, 40, 201, 200, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BridgeCorridor(Route, -40, 40, -200, 200, -1));
        Assert.Throws<ArgumentException>(() => new BridgeCorridor(default, -40, 40, -200, 200, 30));
    }

    [Fact]
    public void TerrainLogic_RegistersClearsAndTakesMaximumWeight()
    {
        var logic = new TerrainLogic();
        Assert.Equal(0f, logic.GetBridgeCorridorPoseWeight([new Vector2(5f, 5f)]));

        var corridor = CreateCorridor();
        logic.RegisterBridgeCorridor(corridor);
        AssertWeightsMatch(logic, corridor);

        logic.ClearBridgeSurfaces();
        Assert.Equal(0f, logic.GetBridgeCorridorPoseWeight([new Vector2(5f, 5f)]));

        var nearCorridor = CreateCorridor();
        var farCorridor = new BridgeCorridor(Route, -40, 40, 500, 600, 30);
        logic.RegisterBridgeCorridor(nearCorridor);
        logic.RegisterBridgeCorridor(farCorridor);

        // Near corridor gives 0.5, far corridor 0: the maximum is 0.5.
        Assert.Equal(0.5, (double)logic.GetBridgeCorridorPoseWeight([new Vector2(0f, 215f)]), Tolerance);
        // Far corridor gives 1, near corridor 0: the maximum is 1.
        Assert.Equal(1f, logic.GetBridgeCorridorPoseWeight([new Vector2(0f, 530f)]));
    }

    [Fact]
    public void CanAffectFootprint_CentreInsideIsTrue()
    {
        var corridor = CreateCorridor();

        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 0f), 1));
        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 150f), 0));
    }

    [Fact]
    public void CanAffectFootprint_FarAlongOrAcrossIsFalse()
    {
        var corridor = CreateCorridor();

        Assert.False(corridor.CanAffectFootprint(new Vector2(0f, 500f), 1));
        Assert.False(corridor.CanAffectFootprint(new Vector2(500f, 50f), 1));
    }

    [Fact]
    public void CanAffectFootprint_BlendOnOneAxisButOutsideOtherIsFalse()
    {
        var corridor = CreateCorridor();

        // Along is 14 from the toe (inside the 30 blend), across is 59 from the band (outside it).
        Assert.False(corridor.CanAffectFootprint(new Vector2(100f, 215f), 1));
    }

    [Fact]
    public void CanAffectFootprint_JustInsideAndJustOutsideTheBlend()
    {
        var corridor = CreateCorridor();

        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 229.9f), 0));
        Assert.False(corridor.CanAffectFootprint(new Vector2(0f, 230f), 0));
    }

    [Fact]
    public void CanAffectFootprint_ZeroBlendNeedsOverlapOnBothAxes()
    {
        var corridor = CreateCorridor(0);

        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 200f), 0));
        Assert.False(corridor.CanAffectFootprint(new Vector2(0f, 200.5f), 0));
        Assert.False(corridor.CanAffectFootprint(new Vector2(100f, 50f), 0));
    }

    [Fact]
    public void CanAffectFootprint_DiagonalRouteJudgesByRouteFrame()
    {
        // Route from (0, 0) to (100, 100), band 40 either side. The probe points lie at lateral 60 and 80 but
        // their axis-aligned coordinates are not the route's, so the route frame must decide.
        var diagonal = new BridgeCorridor(new BridgeRoute(new Vector2(0f, 0f), new Vector2(100f, 100f)), -40, 40, 0, 150, 30);

        // Lateral 60 (20 past the band, inside the 30 blend).
        Assert.True(diagonal.CanAffectFootprint(new Vector2(92.4f, 7.6f), 0));

        // Lateral 80 (40 past the band, outside the blend).
        Assert.False(diagonal.CanAffectFootprint(new Vector2(106.6f, -6.6f), 0));
    }

    [Fact]
    public void CanAffectFootprint_CentreOutsideTheBandDependsOnTheRadius()
    {
        var corridor = CreateCorridor();

        Assert.False(corridor.CanAffectFootprint(new Vector2(0f, 240f), 0));
        Assert.False(corridor.CanAffectFootprint(new Vector2(0f, 240f), 5));
        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 240f), 45));
    }

    [Fact]
    public void CanAffectFootprint_UnknownInputsNeverReject()
    {
        var corridor = CreateCorridor();

        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 240f), -1));
        Assert.True(corridor.CanAffectFootprint(new Vector2(0f, 240f), double.NaN));
        Assert.True(corridor.CanAffectFootprint(new Vector2(float.NaN, 0f), 1));
        Assert.True(corridor.CanAffectFootprint(new Vector2(float.PositiveInfinity, 0f), 1));
    }

    [Fact]
    public void CanAffectFootprint_FalseMeansNoSampleSetInsideHasWeight()
    {
        var random = new Random(20261130);
        var diagonalRoute = new BridgeRoute(new Vector2(0f, 0f), new Vector2(100f, 100f));
        var corridors = new[]
        {
            new BridgeCorridor(diagonalRoute, -40, 40, 0, 150, 0),
            new BridgeCorridor(diagonalRoute, -40, 40, 0, 150, 40),
            new BridgeCorridor(Route, -40, 40, -200, 200, 0),
            new BridgeCorridor(Route, -40, 40, -200, 200, 40),
        };
        var radii = new double[] { 0, 5, 20, 60 };
        var reachableDiscs = 0;
        var positiveSets = 0;
        var violations = 0;

        foreach (var corridor in corridors)
        {
            for (var x = -300f; x <= 300f; x += 25f)
            {
                for (var y = -300f; y <= 300f; y += 25f)
                {
                    foreach (var radius in radii)
                    {
                        var centre = new Vector2(x, y);
                        var reachable = corridor.CanAffectFootprint(centre, radius);
                        reachableDiscs += reachable ? 1 : 0;

                        for (var trial = 0; trial < 200; trial++)
                        {
                            var samples = new Vector2[4];

                            for (var index = 0; index < samples.Length; index++)
                            {
                                var angle = random.NextDouble() * Math.Tau;
                                var distance = radius * Math.Sqrt(random.NextDouble());
                                samples[index] = centre + new Vector2((float)(distance * Math.Cos(angle)), (float)(distance * Math.Sin(angle)));
                            }

                            var weight = corridor.PoseWeight(samples);

                            if (!reachable && weight != 0f)
                            {
                                violations++;
                            }

                            if (weight > 0f)
                            {
                                positiveSets++;
                            }
                        }
                    }
                }
            }
        }

        Assert.Equal(0, violations);

        // Positive controls: the sweep must include reachable discs and weighted sample sets.
        Assert.True(reachableDiscs > 0);
        Assert.True(positiveSets > 0);
        var control = CreateCorridor();
        Assert.Equal(0.5, (double)control.PoseWeight([new Vector2(0f, 215f)]), Tolerance);
        Assert.True(control.CanAffectFootprint(new Vector2(0f, 215f), 0));
    }

    private static void AssertWeightsMatch(TerrainLogic logic, BridgeCorridor corridor)
    {
        foreach (var samples in new[]
        {
            new[] { new Vector2(0f, 0f) },
            new[] { new Vector2(0f, 215f) },
            new[] { new Vector2(0f, 230f) },
            new[] { new Vector2(45f, 100f) },
            new[] { new Vector2(45f, 215f) },
            new[] { new Vector2(0f, 215f), new Vector2(45f, 215f) },
            new[] { new Vector2(0f, 215f), new Vector2(0f, 230f) }
        })
        {
            Assert.Equal((double)corridor.PoseWeight(samples), (double)logic.GetBridgeCorridorPoseWeight(samples), Tolerance);
        }
    }
}
