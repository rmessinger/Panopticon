#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Constructs <see cref="TerrainLogic"/> directly instead of through <c>MockedGameTest</c>: the mocked game
/// holds a fixed 2 by 2 height map, and the deformation path needs a map of known size and bit depth.
/// </summary>
public sealed class TerrainLogicDeformationTests
{
    private const int Size = 40;

    // HeightMap renders Width x Height lattice points, one less than the elevation grid.
    private const int RenderedLattice = Size - 1;

    private const int CentreX = 20;

    private const int CentreY = 20;

    private const float Radius = 4f * HeightMap.HorizontalScale;

    private const float Depth = 1.5f;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyDeformationLowersHeightsToProfileWithinOneElevationStep(bool sixteenBit)
    {
        var (logic, data) = Build(sixteenBit);
        var stamp = Stamp();
        var step = data.VerticalScale;

        logic.ApplyDeformation(stamp);

        var checkedVertices = 0;

        for (var y = 0; y < RenderedLattice; y++)
        {
            for (var x = 0; x < RenderedLattice; x++)
            {
                var r = Distance(x, y, stamp);
                var expected = ExpectedHeight(data, stamp, x, y);
                var height = logic.HeightMap.GetHeight(x, y);

                // Excavated vertices follow the profile. The float boundary of the disc can round to zero
                // excavation and receive deposit instead, as can the whole ring out to the inclusive 2.5R reach.
                if (logic.Deformation.GetExcavation(x, y) > 0 || r > (2.5f * Radius))
                {
                    Assert.InRange(height, expected - step, expected + step);
                    Assert.InRange(
                        logic.GetGroundHeight(x * HeightMap.HorizontalScale, y * HeightMap.HorizontalScale),
                        expected - step,
                        expected + step);
                }
                else
                {
                    Assert.True(height >= expected - step, $"Vertex ({x},{y}) was lowered below the base height.");
                }

                if (r < Radius)
                {
                    checkedVertices++;
                }
            }
        }

        Assert.True(checkedVertices > 20);
    }

    [Fact]
    public void RimVerticesRiseAboveBase()
    {
        var (logic, data) = Build(sixteenBit: false);
        var stamp = Stamp();
        var step = data.VerticalScale;

        logic.ApplyDeformation(stamp);

        var raised = 0;

        for (var y = 0; y < RenderedLattice; y++)
        {
            for (var x = 0; x < RenderedLattice; x++)
            {
                var r = Distance(x, y, stamp);

                if (r >= Radius && r < (1.2f * Radius) && logic.HeightMap.GetHeight(x, y) > (ExpectedHeight(data, stamp, x, y) + step))
                {
                    raised++;
                }
            }
        }

        Assert.True(raised > 0, "No rim vertex rose above the base height.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BilinearQueryBetweenDeformedVerticesMatchesProfileWithinOneElevationStep(bool sixteenBit)
    {
        var (logic, data) = Build(sixteenBit);
        var stamp = Stamp();
        var step = data.VerticalScale;

        logic.ApplyDeformation(stamp);

        var left = ExpectedHeight(data, stamp, CentreX, CentreY);
        var right = ExpectedHeight(data, stamp, CentreX + 1, CentreY);
        var midpoint = logic.HeightMap.GetHeight((CentreX + 0.5f) * HeightMap.HorizontalScale, CentreY * HeightMap.HorizontalScale);

        Assert.InRange(midpoint, ((left + right) / 2f) - step, ((left + right) / 2f) + step);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NormalsChangeInsideChangedBoundsAndStayUnchangedOutside(bool sixteenBit)
    {
        var (logic, _) = Build(sixteenBit);
        var before = (Vector3[,])logic.HeightMap.Normals.Clone();
        Rectangle? changedBounds = null;
        logic.HeightsChanged += bounds => changedBounds = bounds;

        logic.ApplyDeformation(Stamp());

        Assert.NotNull(changedBounds);
        var inflated = changedBounds.Value;
        var after = logic.HeightMap.Normals;

        for (var y = 0; y < after.GetLength(1); y++)
        {
            for (var x = 0; x < after.GetLength(0); x++)
            {
                var insideInflated = x >= inflated.Left - 1 && x <= inflated.Right
                    && y >= inflated.Top - 1 && y <= inflated.Bottom;

                if (!insideInflated)
                {
                    Assert.Equal(before[x, y], after[x, y]);
                }
            }
        }

        Assert.NotEqual(before[CentreX + 3, CentreY], after[CentreX + 3, CentreY]);
        Assert.NotEqual(before[CentreX - 3, CentreY], after[CentreX - 3, CentreY]);
    }

    [Fact]
    public void HeightsChangedFiresOncePerChangingStampWithBoundsCoveringEveryChangedVertex()
    {
        var (logic, _) = Build(sixteenBit: false);
        var received = new List<Rectangle>();
        logic.HeightsChanged += received.Add;

        var first = Stamp();
        logic.ApplyDeformation(first);

        Assert.Single(received);
        var bounds = received[0];

        for (var y = 0; y < RenderedLattice; y++)
        {
            for (var x = 0; x < RenderedLattice; x++)
            {
                if (logic.Deformation.GetDelta(x, y) != 0f)
                {
                    Assert.InRange(x, bounds.Left, bounds.Right - 1);
                    Assert.InRange(y, bounds.Top, bounds.Bottom - 1);
                }
            }
        }

        for (var y = 0; y < RenderedLattice; y++)
        {
            for (var x = 0; x < RenderedLattice; x++)
            {
                if (Distance(x, y, first) < 0.9f * Radius)
                {
                    Assert.InRange(x, bounds.Left, bounds.Right - 1);
                    Assert.InRange(y, bounds.Top, bounds.Bottom - 1);
                }
            }
        }

        logic.ApplyDeformation(new TerrainDeformationStamp(new Vector2(30 * HeightMap.HorizontalScale, 30 * HeightMap.HorizontalScale), Radius, Depth));
        Assert.Equal(2, received.Count);
    }

    [Fact]
    public void NoOpStampDoesNotRaiseHeightsChanged()
    {
        var (logic, _) = Build(sixteenBit: false);
        var raised = 0;
        logic.HeightsChanged += _ => raised++;
        var stamp = Stamp();

        logic.ApplyDeformation(stamp);
        Assert.Equal(1, raised);

        // A zero-depth stamp changes nothing, even with ejecta inside the disc.
        logic.ApplyDeformation(new TerrainDeformationStamp(stamp.Center, Radius, 0f));
        Assert.Equal(1, raised);

        logic.ApplyDeformation(new TerrainDeformationStamp(new Vector2(-500f, -500f), Radius, Depth));
        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData(false, 255)]
    [InlineData(true, 65535)]
    public void SetHeightClampsToBitDepthRange(bool sixteenBit, int maxElevation)
    {
        var (logic, data) = Build(sixteenBit);

        logic.HeightMap.SetHeight(3, 3, -50f);
        Assert.Equal(0f, logic.HeightMap.GetHeight(3, 3));

        logic.HeightMap.SetHeight(3, 3, 1_000_000f);
        Assert.Equal(maxElevation * data.VerticalScale, logic.HeightMap.GetHeight(3, 3));
    }

    private static (TerrainLogic Logic, HeightMapData Data) Build(bool sixteenBit)
    {
        var elevations = new ushort[Size, Size];

        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                elevations[x, y] = (ushort)BaseElevation(x, y, sixteenBit);
            }
        }

        var data = sixteenBit ? HeightMapData.Create16Bit(0, elevations) : HeightMapData.Create(0, elevations);
        var logic = new TerrainLogic();
        logic.SetHeightMapData(data);
        return (logic, data);
    }

    // Base elevations come from a formula because the height map writes through the shared Elevations array.
    private static int BaseElevation(int x, int y, bool sixteenBit) => (sixteenBit ? 30000 : 100) + ((x + y) % 3);

    private static TerrainDeformationStamp Stamp() =>
        new(new Vector2(CentreX * HeightMap.HorizontalScale, CentreY * HeightMap.HorizontalScale), Radius, Depth);

    private static float ExpectedHeight(HeightMapData data, TerrainDeformationStamp stamp, int x, int y) =>
        (BaseElevation(x, y, data.ElevationsAre16Bit) * data.VerticalScale) + ProfileDelta(Distance(x, y, stamp));

    private static float Distance(int x, int y, TerrainDeformationStamp stamp)
    {
        var dx = (x * HeightMap.HorizontalScale) - stamp.Center.X;
        var dy = (y * HeightMap.HorizontalScale) - stamp.Center.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static float ProfileDelta(float r)
    {
        if (r >= Radius)
        {
            return 0f;
        }

        var t = r / Radius;
        return -Depth * (1f - (t * t));
    }
}
