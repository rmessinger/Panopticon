#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Preview;
using Xunit;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedBuildingKitTests
{
    private const double MetersPerGameUnit = 0.3048;
    private static readonly GeneratedBuildingKitPoint[] RectA = [new(0, 0), new(30, 0), new(30, 10), new(0, 10)];

    [Fact]
    public void DoorOnLongestWallUsesGroundAndFacesOutward()
    {
        var door = GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 130, (_, _) => 100);
        Assert.Null(door.SkipReason);
        Assert.Equal(0, door.EdgeIndex);
        Assert.Equal(15, door.SCenter, 9);
        Assert.Equal(new GeneratedBuildingKitPoint(15, 0), door.Center);
        var quad = Assert.IsType<GeneratedBuildingKitQuad>(door.Quad);
        AssertQuad(quad, 15 - GeneratedBuildingKit.DoorWidthMeters / MetersPerGameUnit / 2, -GeneratedBuildingKit.DetailInsetGameUnits, 15 + GeneratedBuildingKit.DoorWidthMeters / MetersPerGameUnit / 2, -GeneratedBuildingKit.DetailInsetGameUnits, 100, 100 + GeneratedBuildingKit.DoorHeightMeters / MetersPerGameUnit, 0, -1, 0);
        Assert.Equal((0d, 1d), (quad.BottomLeft.U, quad.BottomLeft.V));
        Assert.Equal((1d, 1d), (quad.BottomRight.U, quad.BottomRight.V));
        Assert.Equal((1d, 0d), (quad.TopRight.U, quad.TopRight.V));
        Assert.Equal((0d, 0d), (quad.TopLeft.U, quad.TopLeft.V));
        AssertTrianglesFaceNormal(quad);
    }

    [Fact]
    public void DoorSamplesGroundAtItsCenter()
    {
        GeneratedBuildingKitPoint? sampled = null;
        var door = GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 130, (x, y) =>
        {
            sampled = new GeneratedBuildingKitPoint(x, y);
            return 100 + x / 10;
        });
        Assert.Equal(new GeneratedBuildingKitPoint(15, 0), sampled);
        Assert.Equal(101.5, door.Quad!.BottomLeft.Z, 9);
    }

    [Fact]
    public void DoorReportsSkipReasonsAndEaveBoundary()
    {
        Assert.Equal(GeneratedBuildingKit.SkipNoRing, GeneratedBuildingKit.PlaceDoor([new(0, 0), new(1, 0)], MetersPerGameUnit, 1, 130, (_, _) => 0).SkipReason);
        GeneratedBuildingKitPoint[] small = [new(0, 0), new(4, 0), new(4, 3), new(0, 3)];
        Assert.Equal(GeneratedBuildingKit.SkipWallTooShort, GeneratedBuildingKit.PlaceDoor(small, MetersPerGameUnit, 1, 130, (_, _) => 0).SkipReason);
        Assert.Equal(GeneratedBuildingKit.SkipWallTooLow, GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 105, (_, _) => 100).SkipReason);
        Assert.Null(GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 107, (_, _) => 100).SkipReason);
    }

    [Fact]
    public void DoorIsIndependentOfRingOrientation()
    {
        var normal = GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 130, (_, _) => 100);
        var reversed = GeneratedBuildingKit.PlaceDoor(RectA.Reverse().ToArray(), MetersPerGameUnit, 1, 130, (_, _) => 100);
        Assert.Equal(normal.Quad, reversed.Quad);
    }

    [Fact]
    public void WindowsFollowEdgesPositionsAndRows()
    {
        var door = GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 1, 130, (_, _) => 100);
        var windows = GeneratedBuildingKit.PlaceWindows(RectA, 9.4, MetersPerGameUnit, 1, 100, door);
        Assert.Equal(18, windows.Quads.Count);
        Assert.Empty(windows.Skips);
        var edgeOne = windows.Quads[6];
        Assert.Equal(30.1, (edgeOne.BottomLeft.X + edgeOne.BottomRight.X) / 2, 9);
        Assert.Equal(5, (edgeOne.BottomLeft.Y + edgeOne.BottomRight.Y) / 2, 9);
        Assert.Equal((1d, 0d, 0d), (edgeOne.NormalX, edgeOne.NormalY, edgeOne.NormalZ));
        Assert.Equal(100 + GeneratedBuildingKit.WindowSillMeters / MetersPerGameUnit, windows.Quads[0].BottomLeft.Z, 9);
        Assert.Equal(100 + (GeneratedBuildingKit.WindowSillMeters + GeneratedBuildingKit.WindowRowSpacingMeters) / MetersPerGameUnit, windows.Quads[1].BottomLeft.Z, 9);
        Assert.Equal(100 + (GeneratedBuildingKit.WindowSillMeters + 2 * GeneratedBuildingKit.WindowRowSpacingMeters) / MetersPerGameUnit, windows.Quads[2].BottomLeft.Z, 9);
    }

    [Fact]
    public void WindowsRespectHeightRowsAndShortWalls()
    {
        var oneRow = GeneratedBuildingKit.PlaceWindows(RectA, 3.2, MetersPerGameUnit, 1, 100, null);
        Assert.Equal(6, oneRow.Quads.Count);
        var tooLow = GeneratedBuildingKit.PlaceWindows(RectA, 1.6, MetersPerGameUnit, 1, 100, null);
        Assert.Empty(tooLow.Quads);
        Assert.Equal(1, tooLow.Skips[GeneratedBuildingKit.SkipBuildingTooLow]);
        GeneratedBuildingKitPoint[] shortRing = [new(0, 0), new(8, 0), new(8, 3), new(0, 3)];
        var shortWalls = GeneratedBuildingKit.PlaceWindows(shortRing, 9.4, MetersPerGameUnit, 1, 100, null);
        Assert.Empty(shortWalls.Quads);
        Assert.Equal(4, shortWalls.Skips[GeneratedBuildingKit.SkipWallTooShort]);
    }

    [Fact]
    public void WindowsExcludeDoorSpanOncePerPosition()
    {
        GeneratedBuildingKitPoint[] ring = [new(0, 0), new(20, 0), new(20, 10), new(0, 10)];
        var door = GeneratedBuildingKit.PlaceDoor(ring, MetersPerGameUnit, 1, 130, (_, _) => 100);
        var windows = GeneratedBuildingKit.PlaceWindows(ring, 9.4, MetersPerGameUnit, 1, 100, door);
        Assert.Equal(9, windows.Quads.Count);
        Assert.Equal(1, windows.Skips[GeneratedBuildingKit.SkipDoorSpan]);
    }

    [Fact]
    public void VerticalExaggerationAffectsHeightsNotWindowRows()
    {
        var door = GeneratedBuildingKit.PlaceDoor(RectA, MetersPerGameUnit, 2, 130, (_, _) => 100);
        Assert.Equal(100 + 2 * GeneratedBuildingKit.DoorHeightMeters / MetersPerGameUnit, door.Quad!.TopLeft.Z, 9);
        var windows = GeneratedBuildingKit.PlaceWindows(RectA, 9.4, MetersPerGameUnit, 2, 100, null);
        Assert.Equal(18, windows.Quads.Count);
        Assert.Equal(100 + 2 * GeneratedBuildingKit.WindowSillMeters / MetersPerGameUnit, windows.Quads[0].BottomLeft.Z, 9);
        Assert.Equal(2 * GeneratedBuildingKit.WindowHeightMeters / MetersPerGameUnit, windows.Quads[0].TopLeft.Z - windows.Quads[0].BottomLeft.Z, 9);
    }

    [Fact]
    public void ChimneyFitsRoofFrameWithFiveOutwardFaces()
    {
        var pitch = Math.Tan(35 * Math.PI / 180);
        var frame = new GeneratedBuildingKitRoofFrame(new(15, 5), new(1, 0), new(0, 1), -15, 15, 5, 130 + pitch * 5, pitch);
        var chimney = GeneratedBuildingKit.PlaceChimney(frame, RectA, MetersPerGameUnit, 1);
        Assert.Null(chimney.SkipReason);
        Assert.Equal(5, chimney.Faces.Count);
        var half = GeneratedBuildingKit.ChimneySideMeters / MetersPerGameUnit / 2;
        var uCenter = frame.RidgeUMin + 0.75 * (frame.RidgeUMax - frame.RidgeUMin);
        var nHalf = Math.Min(half, 0.25 * frame.TMax);
        var tCenter = Math.Min(0.35 * frame.TMax, frame.TMax - nHalf);
        var centerX = frame.Origin.X + uCenter * frame.Axis.X + tCenter * frame.Perpendicular.X;
        var centerY = frame.Origin.Y + uCenter * frame.Axis.Y + tCenter * frame.Perpendicular.Y;
        var chimneyVertices = chimney.Faces.SelectMany(face => new[] { face.BottomLeft, face.BottomRight, face.TopRight, face.TopLeft }).ToArray();
        Assert.Equal(centerX, (chimneyVertices.Min(vertex => vertex.X) + chimneyVertices.Max(vertex => vertex.X)) / 2, 9);
        Assert.Equal(centerY, (chimneyVertices.Min(vertex => vertex.Y) + chimneyVertices.Max(vertex => vertex.Y)) / 2, 9);
        Assert.Equal(centerX - half, chimneyVertices.Min(vertex => vertex.X), 9);
        Assert.Equal(centerX + half, chimneyVertices.Max(vertex => vertex.X), 9);
        Assert.Equal(centerY - half, chimneyVertices.Min(vertex => vertex.Y), 9);
        Assert.Equal(centerY + half, chimneyVertices.Max(vertex => vertex.Y), 9);
        var expectedBottom = frame.RidgeZ - frame.Pitch * (0.35 * frame.TMax + nHalf);
        var expectedTop = frame.RidgeZ - frame.Pitch * 0.35 * frame.TMax + GeneratedBuildingKit.ChimneyHeightMeters / MetersPerGameUnit;
        Assert.All(chimney.Faces.Take(4), face =>
        {
            Assert.Equal(expectedBottom, face.BottomLeft.Z, 9);
            Assert.Equal(expectedBottom, face.BottomRight.Z, 9);
            Assert.Equal(expectedTop, face.TopRight.Z, 9);
            Assert.Equal(expectedTop, face.TopLeft.Z, 9);
        });
        Assert.All(new[] { chimney.Faces[4].BottomLeft, chimney.Faces[4].BottomRight, chimney.Faces[4].TopRight, chimney.Faces[4].TopLeft }, vertex =>
        {
            Assert.Equal(expectedTop, vertex.Z, 9);
        });
        Assert.Equal(
            new[] { (-1d, 0d, 0d), (1d, 0d, 0d), (0d, -1d, 0d), (0d, 1d, 0d) }.OrderBy(normal => normal),
            chimney.Faces.Take(4).Select(face => (face.NormalX, face.NormalY, face.NormalZ)).OrderBy(normal => normal));
        Assert.Equal(0d, chimney.Faces[4].NormalX);
        Assert.Equal(0d, chimney.Faces[4].NormalY);
        Assert.Equal(1d, chimney.Faces[4].NormalZ);
        Assert.All(chimney.Faces, AssertTrianglesFaceNormal);
    }

    [Fact]
    public void ChimneyClampsTowardRidgeAndRejectsSmallRoof()
    {
        var frame = new GeneratedBuildingKitRoofFrame(new(15, 0), new(1, 0), new(0, 1), -15, 15, 5, 130, 0.5);
        var hull = new[] { new GeneratedBuildingKitPoint(0, -5), new(30, -5), new(30, 0), new(0, 5) };
        var placed = GeneratedBuildingKit.PlaceChimney(frame, hull, MetersPerGameUnit, 1);
        Assert.Null(placed.SkipReason);
        var placedVertices = placed.Faces.SelectMany(face => new[] { face.BottomLeft, face.BottomRight, face.TopRight, face.TopLeft }).ToArray();
        var centerT = (placedVertices.Min(vertex => vertex.Y) + placedVertices.Max(vertex => vertex.Y)) / 2;
        Assert.True(centerT < 0.35 * frame.TMax);
        var maxY = placedVertices.Max(vertex => vertex.Y);
        var plusAtFirstU = 5 - (placedVertices.Min(vertex => vertex.X) * 5 / 30);
        var plusAtSecondU = 5 - (placedVertices.Max(vertex => vertex.X) * 5 / 30);
        Assert.True(maxY <= Math.Min(plusAtFirstU, plusAtSecondU));
        var tinyFrame = frame with { RidgeUMin = 0, RidgeUMax = 15, TMax = 1 };
        GeneratedBuildingKitPoint[] tiny = [new(0, -1), new(30, -1), new(15, 1)];
        var rejected = GeneratedBuildingKit.PlaceChimney(tinyFrame, tiny, MetersPerGameUnit, 1);
        Assert.Equal(GeneratedBuildingKit.SkipRoofTooSmall, rejected.SkipReason);
        Assert.Empty(rejected.Faces);
    }

    [Fact]
    public void WindowsOnTwoPointRingReportNoRing()
    {
        var result = GeneratedBuildingKit.PlaceWindows([new(0, 0), new(1, 0)], 9.4, MetersPerGameUnit, 1, 100, null);
        Assert.Empty(result.Quads);
        Assert.Equal(1, result.Skips[GeneratedBuildingKit.SkipNoRing]);
    }

    [Fact]
    public void ChimneyRejectsZeroLengthRidge()
    {
        var frame = new GeneratedBuildingKitRoofFrame(new(0, 0), new(1, 0), new(0, 1), 2, 2, 5, 130, 0.5);
        var result = GeneratedBuildingKit.PlaceChimney(frame, RectA, MetersPerGameUnit, 1);
        Assert.Equal(GeneratedBuildingKit.SkipRoofTooSmall, result.SkipReason);
        Assert.Empty(result.Faces);
    }

    [Fact]
    public void QuadTrianglesAreSwappedWhenWindingOpposesNormal()
    {
        var bl = new BuildingVertex(0, 0, 0, 0, 0, 1);
        var br = new BuildingVertex(0, 1, 0, 0, 0, 1);
        var tr = new BuildingVertex(1, 1, 0, 0, 0, 1);
        var tl = new BuildingVertex(1, 0, 0, 0, 0, 1);
        var quad = new GeneratedBuildingKitQuad(bl, br, tr, tl, 0, 0, 1);
        var triangles = quad.Triangles();
        Assert.Equal((br, bl, tl), (triangles[0].A, triangles[0].B, triangles[0].C));
    }

    [Fact]
    public void WindowPlacementIsDeterministic()
    {
        var first = GeneratedBuildingKit.PlaceWindows(RectA, 9.4, MetersPerGameUnit, 1, 100, null);
        var second = GeneratedBuildingKit.PlaceWindows(RectA, 9.4, MetersPerGameUnit, 1, 100, null);
        Assert.Equal(first.Quads, second.Quads);
        Assert.Equal(first.Skips, second.Skips);
    }

    private static void AssertQuad(GeneratedBuildingKitQuad quad, double left, double bottom, double right, double top, double zBottom, double zTop, double nx, double ny, double nz)
    {
        Assert.Equal(left, quad.BottomLeft.X, 9);
        Assert.Equal(bottom, quad.BottomLeft.Y, 9);
        Assert.Equal(right, quad.BottomRight.X, 9);
        Assert.Equal(top, quad.TopLeft.Y, 9);
        Assert.Equal(zBottom, quad.BottomLeft.Z, 9);
        Assert.Equal(zTop, quad.TopLeft.Z, 9);
        Assert.Equal((nx, ny, nz), (quad.NormalX, quad.NormalY, quad.NormalZ));
    }

    private static void AssertTrianglesFaceNormal(GeneratedBuildingKitQuad quad)
    {
        foreach (var (a, b, c) in quad.Triangles())
        {
            var ab = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            var ac = (c.X - a.X, c.Y - a.Y, c.Z - a.Z);
            var dot = (ab.Item2 * ac.Item3 - ab.Item3 * ac.Item2) * quad.NormalX
                + (ab.Item3 * ac.Item1 - ab.Item1 * ac.Item3) * quad.NormalY
                + (ab.Item1 * ac.Item2 - ab.Item2 * ac.Item1) * quad.NormalZ;
            Assert.True(dot > 0);
        }

    }
}
