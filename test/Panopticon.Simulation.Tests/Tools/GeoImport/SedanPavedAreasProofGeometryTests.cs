using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Interchange;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Unit tests for the pure geometry and id helpers of the WP1149 installed proof.</summary>
public sealed class SedanPavedAreasProofGeometryTests
{
    [Fact]
    public void ParseRoadObjectId_ReadsPlainFeatureId()
    {
        var id = SedanPavedAreasProofFlow.ParseRoadObjectId("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_12_Start");

        Assert.Equal("TRONROUT0000002427383835", id.FeatureId);
        Assert.Equal("sedan-proof-roads", id.SourceId);
        Assert.Equal("0", id.PartId);
        Assert.Equal(12, id.Index);
        Assert.True(id.IsStart);
    }

    [Fact]
    public void ParseRoadObjectId_ReadsClippedIdContainingUnderscoreA()
    {
        var id = SedanPavedAreasProofFlow.ParseRoadObjectId("Road_TRONROUT0000002427383801_a/sedan-proof-roads/TRONROUT0000002427383801_a#0_3_End");

        Assert.Equal("TRONROUT0000002427383801_a", id.FeatureId);
        Assert.Equal("sedan-proof-roads", id.SourceId);
        Assert.Equal(3, id.Index);
        Assert.False(id.IsStart);
    }

    [Theory]
    [InlineData("TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_1_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383836#0_1_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_x_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_1_Middle")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835_1_Start")]
    public void ParseRoadObjectId_RejectsOtherShapes(string stableId)
    {
        Assert.Throws<InvalidDataException>(() => SedanPavedAreasProofFlow.ParseRoadObjectId(stableId));
    }

    [Fact]
    public void PolylineInsideLength_CrossingSquareWithHoleSubtractsTheHole()
    {
        var square = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));
        var road = new[] { new Vector2d(-5, 5), new Vector2d(15, 5) };

        Assert.Equal(8.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void PolylineInsideLength_StartingInsideCountsOnlyTheInsidePart()
    {
        var square = Square(0, 0, 10, 10, hole: null);
        var road = new[] { new Vector2d(5, 5), new Vector2d(15, 5) };

        Assert.Equal(5.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void PolylineInsideLength_OutsidePolylineIsZero()
    {
        var square = Square(0, 0, 10, 10, hole: null);
        var road = new[] { new Vector2d(-5, -5), new Vector2d(-5, 15) };

        Assert.Equal(0.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void RingArea_IsOrientationFreeAndHolesSubtract()
    {
        var outer = new[] { new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10) };
        var reversed = new[] { new Vector2d(0, 10), new Vector2d(10, 10), new Vector2d(10, 0), new Vector2d(0, 0) };

        Assert.Equal(100.0, SedanPavedAreasProofFlow.RingArea(outer), 9);
        Assert.Equal(100.0, SedanPavedAreasProofFlow.RingArea(reversed), 9);

        var holed = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));
        Assert.Equal(96.0, SedanPavedAreasProofFlow.PolygonArea(holed), 9);
    }

    [Fact]
    public void PointInPolygon_HonoursHoles()
    {
        var square = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));

        Assert.True(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(1, 1)));
        Assert.False(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(5, 5)));
        Assert.False(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(11, 1)));
    }

    [Fact]
    public void LocalBlockFill_FullCoveragePasses()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        var changed = Filled(side, (_, _) => true);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(16, result.BlocksEvaluated);
        Assert.Equal(0, result.BlocksFailed);
        Assert.True(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_CheckerHolePatternFails()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        // Every other 4 by 4 cell is unchanged: each 16 by 16 block is 50 percent changed.
        var changed = Filled(side, (x, y) => ((x / 4) + (y / 4)) % 2 == 0);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(16, result.BlocksEvaluated);
        Assert.Equal(16, result.BlocksFailed);
        Assert.False(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_TriangularHoleFails()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        // A ragged unchanged triangle in the upper-left corner, as a grass hole inside the lot would show.
        var changed = Filled(side, (x, y) => x + y >= 32);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.True(result.BlocksFailed > 0);
        Assert.False(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_BlocksMostlyOutsideTheOverlayAreIgnored()
    {
        const int side = 64;
        // Eligible only in an 8 by 8 corner: no block reaches 90 percent coverage.
        var eligible = Filled(side, (x, y) => x < 8 && y < 8);
        var changed = Filled(side, (_, _) => false);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(0, result.BlocksEvaluated);
        Assert.Equal(0, result.BlocksFailed);
        Assert.True(result.Passed);
    }

    [Fact]
    public void PavedDelta_RejectsChangedBuildingMember()
    {
        var off = PackageMembers(("buildings/buildings.json", "old"), ("manifest.json", "a"), ("vectors/vector-features.json", "a"));
        var on = PackageMembers(("buildings/buildings.json", "new"), ("manifest.json", "b"), ("vectors/vector-features.json", "b"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void PavedDelta_RejectsOmittedScopedMember()
    {
        var off = PackageMembers(("layers/masks_0_0.bin", "a"), ("manifest.json", "a"), ("vectors/vector-features.json", "a"));
        var on = PackageMembers(("manifest.json", "b"), ("vectors/vector-features.json", "b"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void FrozenBaseline_RejectsDriftInScopedTerrainMember()
    {
        var baseline = PackageMembers(("layers/masks_0_0.bin", "frozen"), ("vectors/vector-features.json", "same"));
        var current = PackageMembers(("layers/masks_0_0.bin", "changed"), ("vectors/vector-features.json", "same"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertScopedBaselineIdentity(baseline, current, "synthetic"));
    }

    [Fact]
    public void FrozenBaseline_ScopeExcludesNewBaselineMasksButIncludesTerrainMasks()
    {
        var selected = SedanPavedAreasProofFlow.SelectFrozenScopedMembers(PackageMembers(
            ("layers/baseline-masks_0_0.bin", "new"),
            ("layers/masks_0_0.bin", "frozen"),
            ("buildings/buildings.json", "unscoped")));

        Assert.Equal(new[] { "layers/masks_0_0.bin" }, selected.Keys);
    }

    [Fact]
    public void FrozenBaseline_AcceptsEqualScopedMembers()
    {
        var baseline = PackageMembers(("layers/heights_0_0.bin", "height"), ("layers/masks_0_0.bin", "mask"), ("vectors/vector-features.json", "vectors"));
        var current = PackageMembers(("layers/heights_0_0.bin", "height"), ("layers/masks_0_0.bin", "mask"), ("vectors/vector-features.json", "vectors"));

        SedanPavedAreasProofFlow.AssertScopedBaselineIdentity(baseline, current, "synthetic");
    }

    [Fact]
    public void PavedDelta_AcceptsManifestAndVectorChangesOnly()
    {
        var off = PackageMembers(("layers/masks_0_0.bin", "same"), ("manifest.json", "off"), ("vectors/vector-features.json", "off"));
        var on = PackageMembers(("layers/masks_0_0.bin", "same"), ("manifest.json", "on"), ("vectors/vector-features.json", "on"));

        Assert.Equal(new[] { "manifest.json", "vectors/vector-features.json" }, SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void PackageVersion_RequiresBaselineMaskSchemaVersion()
    {
        SedanPavedAreasProofFlow.AssertCurrentPackageVersion(MapPackageFormat.BaselineMaskPackageVersion, "synthetic");

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertCurrentPackageVersion(MapPackageFormat.TerrainOverlayPackageVersion, "synthetic"));
    }

    [Fact]
    public void DiffMaskAtLeast_CountsOnlyDifferencesAtOrAboveTheThreshold()
    {
        byte[] a = [0, 0, 0, 255, 0, 0, 0, 255, 10, 10, 10, 255];
        byte[] b = [2, 0, 0, 255, 3, 0, 0, 255, 10, 7, 10, 255];

        Assert.Equal(new[] { false, true, true }, SedanPavedAreasProofFlow.DiffMaskAtLeast(a, b, SedanPavedAreasProofFlow.FillChangedChannelDelta));
    }

    [Fact]
    public void OmittedMaskProof_ValidatesFreedCellsAndVersion8PassabilityAcrossPartialRows()
    {
        const int width = 3;
        const int height = 2;
        byte[] actual = [0, 3, 0, 2, 1, 0];
        byte[] old = [0, 3, 3, 2, 1, 0];
        byte[] baseline = [0, 3, 0, 2, 1, 0];
        var freed = new HashSet<int> { 2 };
        var blend = BlendBytes(width, height);
        blend[58] = 0b0000_0010;
        blend[59] = 0b0000_0010;

        var result = SedanOmittedMaskProof.ValidateTransitions(width, height, freed, new HashSet<int> { 1 }, old, actual, baseline, blend, new HashSet<int> { 1 });

        Assert.Equal(1, result.FreedCells);
        Assert.Equal(1, result.FreedByTransition["3->0"]);
        Assert.Equal(1, result.DrawnClaims);
        var originalBlend = BlendBytes(width, height);
        var normalized = SedanOmittedMaskProof.NormalizeBlendTileData(originalBlend, width, height, new HashSet<int> { 2 });
        Assert.Equal(4, normalized[58]);
        Assert.Equal(originalBlend[^115..], normalized[^115..]);
        Assert.True((blend[59] & 2) != 0, "Mask value 1 must be impassable.");
        Assert.Equal(0, blend[59] & 1);
    }

    [Fact]
    public void OmittedMaskProof_ExcludesUnchangedBaselineAndDrawnOverlapFromFreedSet()
    {
        byte[] old = [3, 3, 3, 3];
        byte[] baseline = [3, 0, 2, 0];

        var freed = SedanOmittedMaskProof.EligibleFreedCells(
            new HashSet<int> { 0, 1, 2, 3 },
            new HashSet<int> { 3 },
            old,
            baseline);

        Assert.Equal(new HashSet<int> { 1, 2 }, freed);
    }

    [Fact]
    public void OmittedMaskProof_RejectsPayloadAndPackageBaselineMismatch()
    {
        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.AssertBaselineMatches([0, 3], [0, 2]));
    }

    [Fact]
    public void OmittedMaskProof_ValidatesRepeatedSameRunOmissionListsAcrossPackageInvocations()
    {
        const string omission = "diagnostic: GEO-PKG-046: Omitted building 'source/feature': 1 of 1 part(s) cross the map edge; structures cut by the map edge are not drawn.";
        var log = string.Join('\n',
            "### 2026-12-25T10:00:00-05:00 geoimport package --out /tmp/proof/package-baseline --name map",
            omission,
            "### 2026-12-25T10:00:01-05:00 geoimport package --out /tmp/proof/package-paved-off --name map",
            omission,
            "### 2026-12-25T10:00:02-05:00 geoimport package --out /tmp/proof/package-paved-on --name map",
            omission);

        var parsed = SedanOmittedMaskProof.ParseOmissionInvocations(
            log,
            ["/tmp/proof/package-baseline", "/tmp/proof/package-paved-off", "/tmp/proof/package-paved-on"]);

        Assert.All(parsed.Values, ids => Assert.Equal(new[] { "source/feature" }, ids));
    }

    [Fact]
    public void OmittedMaskProof_RejectsDuplicateOmissionWithinOneInvocation()
    {
        const string omission = "diagnostic: GEO-PKG-046: Omitted building 'source/feature': 1 of 1 part(s) cross the map edge; structures cut by the map edge are not drawn.";
        var log = string.Join('\n',
            "### 2026-12-25T10:00:00-05:00 geoimport package --out /tmp/proof/package-baseline --name map",
            omission,
            omission,
            "### 2026-12-25T10:00:01-05:00 geoimport package --out /tmp/proof/package-paved-off --name map",
            omission,
            "### 2026-12-25T10:00:02-05:00 geoimport package --out /tmp/proof/package-paved-on --name map",
            omission);

        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.ParseOmissionInvocations(
            log,
            ["/tmp/proof/package-baseline", "/tmp/proof/package-paved-off", "/tmp/proof/package-paved-on"]));
    }

    [Fact]
    public void OmittedMaskProof_NormalizesBothCopiesOfChunkSeamCells()
    {
        var members = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["layers/masks_0_0.bin"] = new byte[129],
            ["layers/masks_1_0.bin"] = new byte[2],
            ["retained/BlendTileData.bin"] = BlendBytes(130, 1),
        };
        members["layers/masks_0_0.bin"][128] = 1;

        var normalized = SedanOmittedMaskProof.NormalizeMembers(members, 130, 1, 2, 1, new HashSet<int> { 128 });

        Assert.Equal((byte)3, normalized["layers/masks_0_0.bin"][128]);
        Assert.Equal((byte)3, normalized["layers/masks_1_0.bin"][0]);
        Assert.Equal((byte)1, members["layers/masks_0_0.bin"][128]);
        Assert.Equal((byte)0, members["layers/masks_1_0.bin"][0]);
    }

    [Fact]
    public void OmittedMaskProof_RejectsChangedCellOutsideOmissionAndDrawnFootprints()
    {
        byte[] actual = [1, 0];
        byte[] old = [0, 0];
        byte[] baseline = [0, 0];

        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.ValidateTransitions(
            2, 1, new HashSet<int> { 1 }, new HashSet<int>(), old, actual, baseline, BlendBytes(2, 1)));
    }

    [Fact]
    public void OmittedMaskProof_RejectsFreedDrawnCell()
    {
        byte[] actual = [0, 0];
        byte[] old = [0, 3];
        byte[] baseline = [0, 0];

        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.ValidateTransitions(
            2, 1, new HashSet<int> { 1 }, new HashSet<int> { 1 }, old, actual, baseline, BlendBytes(2, 1)));
    }

    [Fact]
    public void OmittedMaskProof_RejectsFreedCellThatDoesNotMatchBaseline()
    {
        byte[] actual = [0, 1];
        byte[] old = [0, 3];
        byte[] baseline = [0, 0];

        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.ValidateTransitions(
            2, 1, new HashSet<int> { 1 }, new HashSet<int>(), old, actual, baseline, BlendBytes(2, 1)));
    }

    [Fact]
    public void OmittedMaskProof_RejectsBlendPassabilityMismatch()
    {
        byte[] actual = [0, 3];
        byte[] old = [3, 3];
        byte[] baseline = [0, 3];
        var blend = BlendBytes(2, 1);

        Assert.Throws<InvalidDataException>(() => SedanOmittedMaskProof.ValidateTransitions(
            2, 1, new HashSet<int> { 0 }, new HashSet<int>(), old, actual, baseline, blend));
    }

    private static bool[] Filled(int side, Func<int, int, bool> value)
    {
        var mask = new bool[side * side];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                mask[(y * side) + x] = value(x, y);
            }
        }

        return mask;
    }

    private static SortedDictionary<string, string> PackageMembers(params (string Path, string Hash)[] members) =>
        new(members.ToDictionary(member => member.Path, member => member.Hash, StringComparer.Ordinal), StringComparer.Ordinal);

    private static byte[] BlendBytes(int width, int height)
    {
        var size = 10 + (width * height * 8) + (((width + 7) / 8) * height) + 115;
        var bytes = new byte[size];
        bytes[0] = 8;
        BitConverter.GetBytes((uint)(size - 6)).CopyTo(bytes, 2);
        BitConverter.GetBytes((uint)(width * height)).CopyTo(bytes, 6);
        bytes[^1] = 0x5A;
        return bytes;
    }

    private static SedanPavedAreasProofFlow.PlanarPolygon Square(double x0, double y0, double x1, double y1, SedanPavedAreasProofFlow.PlanarPolygon? hole = null)
    {
        var outer = new[] { new Vector2d(x0, y0), new Vector2d(x1, y0), new Vector2d(x1, y1), new Vector2d(x0, y1) };
        var holes = new List<IReadOnlyList<Vector2d>>();
        if (hole is not null)
        {
            holes.Add(hole.Outer);
        }

        return new SedanPavedAreasProofFlow.PlanarPolygon(outer, holes);
    }
}
