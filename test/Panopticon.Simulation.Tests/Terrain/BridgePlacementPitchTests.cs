#nullable enable

using System;
using System.Numerics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Deck direction of a placed bridge: generated bridges take the terrain-sampled anchor direction
/// (the deck pitch equals the anchor slope), legacy bridges and the correction-disabled path keep the
/// MapObject direction.
/// </summary>
public sealed class BridgePlacementPitchTests
{
    private const float DirectionTolerance = 1e-5f;

    private const double PitchTolerance = 1e-4;

    // Installed Sedan 2x bridge 0 (reference: /tmp/opencode/g11-probe/g11b-2x.txt).
    private static readonly Vector3 MapStart = new(753.741f, 1140.312f, 7.441f);

    private static readonly Vector3 MapEnd = new(808.374f, 1159.566f, 1.750f);

    private static readonly Vector3 AnchorStart = new(753.741f, 1140.312f, 6.682f);

    private static readonly Vector3 AnchorEnd = new(808.374f, 1159.566f, 2.845f);

    [Fact]
    public void GeneratedWithCorrection_UsesAnchorDirection_WhenMapSlopeDiffers()
    {
        var direction = Bridge.PlacementDirection(
            generated: true,
            correctionEnabled: true,
            MapStart,
            MapEnd,
            AnchorStart,
            AnchorEnd);

        var expected = Vector3.Normalize(AnchorEnd - AnchorStart);
        AssertDirectionEqual(expected, direction);
    }

    [Fact]
    public void Legacy_UsesMapDirection_RegardlessOfAnchors()
    {
        var direction = Bridge.PlacementDirection(
            generated: false,
            correctionEnabled: true,
            MapStart,
            MapEnd,
            AnchorStart,
            AnchorEnd);

        var expected = Vector3.Normalize(MapEnd - MapStart);
        AssertDirectionEqual(expected, direction);
    }

    [Fact]
    public void GeneratedWithCorrectionDisabled_UsesMapDirection()
    {
        var direction = Bridge.PlacementDirection(
            generated: true,
            correctionEnabled: false,
            MapStart,
            MapEnd,
            AnchorStart,
            AnchorEnd);

        var expected = Vector3.Normalize(MapEnd - MapStart);
        AssertDirectionEqual(expected, direction);
    }

    [Fact]
    public void GeneratedWithCorrection_SedanTwoXBridgeZero_PitchMatchesAnchorSlope()
    {
        var direction = Bridge.PlacementDirection(
            generated: true,
            correctionEnabled: true,
            MapStart,
            MapEnd,
            AnchorStart,
            AnchorEnd);

        // Pitch of the deck direction: atan(dZ / horizontal length) with dZ = -3.837 over 57.927 m.
        var pitch = Math.Atan2(direction.Z, Math.Sqrt((double)direction.X * direction.X + (double)direction.Y * direction.Y));
        Assert.Equal(Math.Atan(-3.837 / 57.927), pitch, PitchTolerance);
        Assert.NotEqual(Math.Atan(-5.690 / 57.927), pitch, PitchTolerance);
    }

    private static void AssertDirectionEqual(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            Vector3.Distance(expected, actual) <= DirectionTolerance,
            $"Expected direction {expected}, actual {actual}.");
    }
}
