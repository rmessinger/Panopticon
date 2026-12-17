using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

using Panopticon.Simulation.GeneratedBuildings;
using Xunit;

namespace Panopticon.Tests.Simulation.GeneratedBuildings;

/// <summary>Footprint clearing on a synthetic one-chunk map: release, shared claims, non-building sources, restore, and old packages.</summary>
public sealed class GeneratedBuildingFootprintsTests
{
    private const int Side = 129;

    [Fact]
    public void ReleasingTheLastClaimantRestoresTheBaseline()
    {
        var footprints = Create(final: Cells((10, 10, 3), (11, 10, 3), (12, 12, 3)), baseline: Cells(), buildings: [Building("A", (10, 10), (11, 10)), Building("B", (12, 12))]);

        var changes = footprints.Release("map/A");

        Assert.Equal(2, changes.Count);
        Assert.All(changes, change => Assert.False(change.Impassable || change.Unbuildable));
        Assert.False(footprints.IsImpassable(10, 10));
        Assert.False(footprints.IsUnbuildable(11, 10));
        Assert.True(footprints.IsImpassable(12, 12), "a cell claimed by a live building stays blocked");
    }

    [Fact]
    public void CellSharedWithASurvivingBuildingStaysBlockedUntilItsLastClaimantIsDestroyed()
    {
        var footprints = Create(final: Cells((10, 10, 3)), baseline: Cells(), buildings: [Building("A", (10, 10)), Building("B", (10, 10))]);

        Assert.Empty(footprints.Release("map/A"));
        Assert.True(footprints.IsImpassable(10, 10));
        Assert.True(footprints.IsUnbuildable(10, 10));

        var changes = footprints.Release("map/B");
        Assert.Equal(new FootprintCellChange(10, 10, false, false), Assert.Single(changes));
        Assert.False(footprints.IsImpassable(10, 10));
    }

    [Fact]
    public void CellBlockedByNonBuildingSourceStaysImpassableWhileItsBuildingBitsClear()
    {
        // The baseline holds an impassable bit (slope or water) under the building; only the unbuildable bit came from the building.
        var footprints = Create(final: Cells((10, 10, 3)), baseline: Cells((10, 10, 1)), buildings: [Building("A", (10, 10))]);

        var changes = footprints.Release("map/A");

        Assert.Equal(new FootprintCellChange(10, 10, true, false), Assert.Single(changes));
        Assert.True(footprints.IsImpassable(10, 10));
        Assert.False(footprints.IsUnbuildable(10, 10));
    }

    [Fact]
    public void CellInsideTheOutsideExtentStaysBlocked()
    {
        // The playable-area exterior sets both bits in the baseline as well as in the final mask.
        var footprints = Create(final: Cells((128, 128, 3)), baseline: Cells((128, 128, 3)), buildings: [Building("A", (128, 128))]);

        Assert.Empty(footprints.Release("map/A"));
        Assert.True(footprints.IsImpassable(128, 128));
        Assert.True(footprints.IsUnbuildable(128, 128));
    }

    [Fact]
    public void PackageWithoutBaselineMasksCannotAttributeItsFootprints()
    {
        var model = Model(baseline: null, final: Cells((10, 10, 3)));

        var footprints = GeneratedBuildingFootprints.TryCreate(model, [Building("A", (10, 10))]);

        Assert.Null(footprints);
    }

    [Fact]
    public void BuildingWithoutClaimedCellsCannotAttributeItsFootprints()
    {
        var model = Model(baseline: Cells(), final: Cells());
        var unattributed = new GeneratedBuilding(
            "map", "U", new Dictionary<string, string>(), 5, "SourceAttribute", 16, "Flat", null, 0, "Test", 0, 0, 0, 0, 10, [], null, claimedCells: null);

        Assert.Null(GeneratedBuildingFootprints.TryCreate(model, [unattributed]));
    }

    [Fact]
    public void SynchronizeRestoresTheStateOfTheLiveSet()
    {
        var footprints = Create(final: Cells((10, 10, 3), (11, 10, 3)), baseline: Cells(), buildings: [Building("A", (10, 10)), Building("B", (11, 10))]);

        // A restore that finds only B alive clears A's cell; a later restore with A alive blocks it again.
        var cleared = footprints.Synchronize(["map/B"]);
        Assert.Equal(new FootprintCellChange(10, 10, false, false), Assert.Single(cleared));
        Assert.False(footprints.IsImpassable(10, 10));

        var restored = footprints.Synchronize(["map/A", "map/B"]);
        Assert.Equal(new FootprintCellChange(10, 10, true, true), Assert.Single(restored));
        Assert.True(footprints.IsImpassable(10, 10));
        Assert.True(footprints.IsUnbuildable(10, 10));
    }

    [Fact]
    public void ReleaseOrderAndRepetitionDoNotChangeTheResult()
    {
        var buildings = new[] { Building("A", (10, 10), (11, 10)), Building("B", (11, 10), (12, 10)), Building("C", (12, 10)) };
        var final = Cells((10, 10, 3), (11, 10, 3), (12, 10, 3));

        var forward = Create(final, Cells(), buildings);
        var backward = Create(final, Cells(), buildings);
        var forwardChanges = Concat(forward.Release("map/A"), forward.Release("map/B"), forward.Release("map/C"));
        var backwardChanges = Concat(backward.Release("map/C"), backward.Release("map/B"), backward.Release("map/A"));

        Assert.Empty(forward.Release("map/B"));
        Assert.Equal(forwardChanges.OrderBy(c => c.X).ThenBy(c => c.Y), backwardChanges.OrderBy(c => c.X).ThenBy(c => c.Y));
        Assert.False(forward.IsImpassable(10, 10));
        Assert.False(backward.IsImpassable(12, 10));
    }

    private static IReadOnlyList<FootprintCellChange> Concat(params IReadOnlyList<FootprintCellChange>[] lists) => lists.SelectMany(list => list).ToArray();

    private static GeneratedBuildingFootprints Create(byte[] final, byte[] baseline, IReadOnlyList<GeneratedBuilding> buildings)
    {
        return GeneratedBuildingFootprints.TryCreate(Model(baseline, final), buildings)
            ?? throw new InvalidOperationException("The synthetic map must attribute its buildings.");
    }

    private static MapInterchange Model(byte[]? baseline, byte[] final)
    {
        return Panopticon.Tests.Content.Importing.MapSources.Package.LegacyMapPackageImporterTests.BuildValidInterchange(baseline, final);
    }

    private static GeneratedBuilding Building(string featureId, params (int X, int Y)[] claims)
    {
        return new GeneratedBuilding(
            "map",
            featureId,
            new Dictionary<string, string>(),
            5,
            "SourceAttribute",
            16,
            "Flat",
            null,
            0,
            "Test",
            0,
            0,
            0,
            0,
            10,
            [],
            null,
            claims.Select(cell => new BuildingLatticeCell(cell.X, cell.Y)).ToArray());
    }

    // Flags are given per (x, y) on the synthetic chunk; index equals y * Side + x.
    private static byte[] Cells(params (int X, int Y, byte Bits)[] cells)
    {
        var flags = new byte[Side * Side];
        foreach (var (x, y, bits) in cells)
        {
            flags[(y * Side) + x] = bits;
        }

        return flags;
    }
}
