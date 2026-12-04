using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tests.Benchmarks;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

public sealed class SedanPackageProofVerifierTests
{
    [Fact]
    public void Six_CoversSixDistinctOperatorFiles_WithLowercaseHexDigests()
    {
        var paths = SedanPackageProofPins.Six.Select(pin => pin.RelativePath).ToList();

        Assert.Equal(6, paths.Count);
        Assert.Equal(6, paths.Distinct().Count());
        Assert.Equal(3, paths.Count(path => path.StartsWith("prepared/", StringComparison.Ordinal)));
        Assert.Equal(2, paths.Count(path => !path.Contains('/')));
        Assert.Equal(1, paths.Count(path => path.StartsWith("preparation/", StringComparison.Ordinal)));

        foreach (var pin in SedanPackageProofPins.Six)
        {
            AssertLowercaseSha256Hex(pin.ExpectedSha256);
        }
    }

    [Fact]
    public void ExpectedFreeze_PinsTheFrozenDigest_WithFivePrimariesAndTwoAlternates()
    {
        Assert.Equal(SedanPackageProofPins.FrozenSelectionDigest, SedanPackageProofPins.ExpectedFreeze.CanonicalDigestSha256);
        Assert.Equal(new[] { "r29c117", "r291c342", "r32c280", "r8c320", "r266c285" }, SedanPackageProofPins.ExpectedFreeze.PrimaryIds);
        Assert.Equal(new[] { "r122c275", "r69c19" }, SedanPackageProofPins.ExpectedFreeze.AlternateIds);
    }

    [Fact]
    public void Verify_ArbitraryFilesAtEveryPin_ReportsSixMismatchedChecksWithActualHashes()
    {
        var scratch = CreateScratchDirectory();

        try
        {
            var written = new Dictionary<string, byte[]>(StringComparer.Ordinal);

            for (var index = 0; index < SedanPackageProofPins.Six.Count; index++)
            {
                var pin = SedanPackageProofPins.Six[index];
                var bytes = BuildArbitraryBytes(index);

                WritePinFile(scratch, pin.RelativePath, bytes);
                written[pin.RelativePath] = bytes;
            }

            var checks = SedanPackageProofPins.Verify(scratch);

            Assert.Equal(6, checks.Count);
            Assert.False(SedanPackageProofPins.AllMatched(checks));

            for (var index = 0; index < checks.Count; index++)
            {
                var pin = SedanPackageProofPins.Six[index];
                var check = checks[index];

                Assert.Equal(pin.RelativePath, check.RelativePath);
                Assert.Equal(pin.ExpectedSha256, check.ExpectedSha256);
                Assert.Equal(SedanPackageProofPinStatus.Mismatched, check.Status);
                Assert.NotNull(check.ActualSha256);
                Assert.Equal(Sha256Hex(written[pin.RelativePath]), check.ActualSha256);
            }
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void Verify_AbsentPinFile_ReportsMissingWithNullHashAndFailsAllMatched()
    {
        var scratch = CreateScratchDirectory();

        try
        {
            const string absentPath = "prepared/sedan-extent.kml";

            foreach (var pin in SedanPackageProofPins.Six)
            {
                if (pin.RelativePath != absentPath)
                {
                    WritePinFile(scratch, pin.RelativePath, [1, 2, 3]);
                }
            }

            var checks = SedanPackageProofPins.Verify(scratch);
            var missing = checks.Single(check => check.RelativePath == absentPath);

            Assert.Equal(SedanPackageProofPinStatus.Missing, missing.Status);
            Assert.Null(missing.ActualSha256);
            Assert.Equal(5, checks.Count(check => check.Status == SedanPackageProofPinStatus.Mismatched));
            Assert.False(SedanPackageProofPins.AllMatched(checks));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void AllMatched_SixConstructedMatchedChecks_ReturnsTrue()
    {
        var checks = SedanPackageProofPins.Six
            .Select(pin => new SedanPackageProofPinCheck(pin.RelativePath, pin.ExpectedSha256, pin.ExpectedSha256, SedanPackageProofPinStatus.Matched))
            .ToList();

        Assert.True(SedanPackageProofPins.AllMatched(checks));
    }

    [Fact]
    public void AllMatched_EmptyOrPartiallyMatchedLists_ReturnsFalse()
    {
        var matched = SedanPackageProofPins.Six.Take(2)
            .Select(pin => new SedanPackageProofPinCheck(pin.RelativePath, pin.ExpectedSha256, pin.ExpectedSha256, SedanPackageProofPinStatus.Matched))
            .ToList();
        var mismatched = new SedanPackageProofPinCheck("other.json", "00", "11", SedanPackageProofPinStatus.Mismatched);

        Assert.False(SedanPackageProofPins.AllMatched([]));
        Assert.False(SedanPackageProofPins.AllMatched([mismatched]));
        Assert.False(SedanPackageProofPins.AllMatched(matched.Append(mismatched).ToList()));
    }

    [Fact]
    public void SampleBilinear_AtExactNode_ReturnsNodeHeightWithZeroFractionsAndNoFlags()
    {
        var elevations = BuildLattice(9, 9);

        var sample = SedanPackageProofGrid.SampleBilinear(elevations, 0, "node", 30d, 20d);

        Assert.Equal(3d, sample.GridX);
        Assert.Equal(2d, sample.GridY);
        Assert.Equal(3, sample.I0);
        Assert.Equal(2, sample.J0);
        Assert.Equal(4, sample.I1);
        Assert.Equal(3, sample.J1);
        Assert.Equal(0d, sample.FractionX);
        Assert.Equal(0d, sample.FractionY);
        Assert.Equal(elevations[3, 2] * SedanPackageProofGrid.HeightQuantumGameUnits, sample.GameZ);
        Assert.False(sample.CrossesChunkSeam);
        Assert.False(sample.TouchesMapEdge);
        Assert.Equal(0, sample.ChunkX);
        Assert.Equal(0, sample.ChunkY);
    }

    [Fact]
    public void SampleBilinear_AtCellCentre_ReturnsTheAverageOfTheFourNodes()
    {
        var elevations = BuildLattice(5, 5);

        var sample = SedanPackageProofGrid.SampleBilinear(elevations, 0, "centre", 35d, 25d);
        var expected = 0.25d * (elevations[3, 2] + elevations[4, 2] + elevations[3, 3] + elevations[4, 3])
            * SedanPackageProofGrid.HeightQuantumGameUnits;

        Assert.Equal(0.5d, sample.FractionX);
        Assert.Equal(0.5d, sample.FractionY);
        Assert.Equal(expected, sample.GameZ);
    }

    [Fact]
    public void SampleBilinear_PastTheLastOrBeforeTheFirstNode_ClampsAndSetsTouchesMapEdge()
    {
        var elevations = BuildLattice(5, 5);

        var pastLast = SedanPackageProofGrid.SampleBilinear(elevations, 0, "east", 60d, 0d);

        Assert.Equal(4, pastLast.I0);
        Assert.Equal(4, pastLast.I1);
        Assert.Equal(1d, pastLast.FractionX);
        Assert.Equal(elevations[4, 0] * SedanPackageProofGrid.HeightQuantumGameUnits, pastLast.GameZ);
        Assert.True(pastLast.TouchesMapEdge);
        Assert.False(pastLast.CrossesChunkSeam);

        var beforeFirst = SedanPackageProofGrid.SampleBilinear(elevations, 0, "west", -30d, 0d);

        Assert.Equal(0, beforeFirst.I0);
        Assert.Equal(1, beforeFirst.I1);
        Assert.Equal(0d, beforeFirst.FractionX);
        Assert.Equal(elevations[0, 0] * SedanPackageProofGrid.HeightQuantumGameUnits, beforeFirst.GameZ);
        Assert.True(beforeFirst.TouchesMapEdge);
    }

    [Fact]
    public void SampleBilinear_NonZeroBorderWidth_ShiftsTheGridCoordinateByTheBorder()
    {
        var elevations = BuildLattice(7, 7);

        var atGameOrigin = SedanPackageProofGrid.SampleBilinear(elevations, 2, "border", 0d, 0d);

        Assert.Equal(2d, atGameOrigin.GridX);
        Assert.Equal(2d, atGameOrigin.GridY);
        Assert.Equal(2, atGameOrigin.I0);
        Assert.Equal(2, atGameOrigin.J0);
        Assert.Equal(0d, atGameOrigin.FractionX);
        Assert.Equal(elevations[2, 2] * SedanPackageProofGrid.HeightQuantumGameUnits, atGameOrigin.GameZ);

        var halfCellPast = SedanPackageProofGrid.SampleBilinear(elevations, 2, "half", 5d, 0d);

        Assert.Equal(2.5d, halfCellPast.GridX);
        Assert.Equal(2, halfCellPast.I0);
        Assert.Equal(3, halfCellPast.I1);
        Assert.Equal(0.5d, halfCellPast.FractionX);
    }

    [Fact]
    public void SampleBilinear_TwoChunkLattice_SetsCrossesChunkSeamOnlyWhenNodesStraddleNode128()
    {
        var elevations = BuildLattice(257, 257);

        var straddling = SedanPackageProofGrid.SampleBilinear(elevations, 0, "seam", 1275d, 1002.5d);

        Assert.Equal(127, straddling.I0);
        Assert.Equal(128, straddling.I1);
        Assert.Equal(0, straddling.ChunkX);
        Assert.Equal(0, straddling.ChunkY);
        Assert.True(straddling.CrossesChunkSeam);
        Assert.False(straddling.TouchesMapEdge);
        Assert.Equal(
            SedanPackageProofGrid.HeightQuantumGameUnits
            * (((4951d + 4964d) * 0.5d * 0.75d) + ((4980d + 4993d) * 0.5d * 0.25d)),
            straddling.GameZ);

        var withinOneChunk = SedanPackageProofGrid.SampleBilinear(elevations, 0, "single", 1004d, 1004d);

        Assert.Equal(100, withinOneChunk.I0);
        Assert.Equal(101, withinOneChunk.I1);
        Assert.False(withinOneChunk.CrossesChunkSeam);
        Assert.False(withinOneChunk.TouchesMapEdge);
    }

    [Fact]
    public void BudgetA_PassesAtExactlyTheEngineeringLimit_AndFailsJustAboveIt()
    {
        const double verticalOriginMeters = 100d;
        const double metersPerGameUnit = 0.5d;
        const double verticalExaggeration = 1d;
        const double gridGameZ = 1000d;

        var atLimit = SedanPackageProofGrid.BudgetA("site", 601d, gridGameZ, verticalOriginMeters, metersPerGameUnit, verticalExaggeration);

        Assert.Equal(1d, atLimit.ResidualMeters);
        Assert.True(atLimit.Passed);
        Assert.Equal(601d, atLimit.TruthMeters);
        Assert.Equal(gridGameZ, atLimit.GridGameZ);
        Assert.Equal(600d, atLimit.RestoredMeters);
        Assert.Equal(
            SedanProofBudgets.RestoredEngineMeters(verticalOriginMeters, gridGameZ, 0d, metersPerGameUnit, verticalExaggeration),
            atLimit.RestoredMeters);

        var aboveLimit = SedanPackageProofGrid.BudgetA("site", 601.0000000001d, gridGameZ, verticalOriginMeters, metersPerGameUnit, verticalExaggeration);

        Assert.True(aboveLimit.ResidualMeters > SedanProofBudgets.EngineeringLimitMeters);
        Assert.False(aboveLimit.Passed);
    }

    [Fact]
    public void BudgetB_PassesAtExactlyOneQuantum_AndFailsJustAboveIt()
    {
        const double gridGameZ = 500d;

        var atLimit = SedanPackageProofGrid.BudgetB("site", gridGameZ + SedanPackageProofGrid.HeightQuantumGameUnits, gridGameZ);

        Assert.Equal(SedanProofBudgets.BudgetBLimitGameUnits, atLimit.ResidualGameUnits);
        Assert.True(atLimit.Passed);

        var aboveLimit = SedanPackageProofGrid.BudgetB("site", 500.0400390625d, gridGameZ);

        Assert.Equal(0.0400390625d, aboveLimit.ResidualGameUnits);
        Assert.False(aboveLimit.Passed);
    }

    [Fact]
    public void HeightQuantumGameUnits_EqualsTheBudgetBLimit()
    {
        Assert.Equal(SedanProofBudgets.BudgetBLimitGameUnits, SedanPackageProofGrid.HeightQuantumGameUnits);
    }

    [Fact]
    public void CellOf_FloorsEachAxisPlusBorder_AndDoesNotClampToTheGrid()
    {
        var bordered = SedanPackageProofGrid.CellOf(25d, -5d, 2);

        Assert.Equal(4, bordered.I);
        Assert.Equal(1, bordered.J);

        var unclamped = SedanPackageProofGrid.CellOf(-15d, 0d, 0);

        Assert.Equal(-2, unclamped.I);
        Assert.Equal(0, unclamped.J);
    }

    [Fact]
    public void Footprint_ReturnsTheChebyshevBlockClampedToTheGrid()
    {
        var interior = SedanPackageProofGrid.Footprint(new SedanPackageProofCell(2, 3), 1, 10, 10);

        Assert.Equal(9, interior.Count);
        Assert.Contains(new SedanPackageProofCell(1, 2), interior);
        Assert.Contains(new SedanPackageProofCell(3, 4), interior);
        Assert.DoesNotContain(new SedanPackageProofCell(0, 3), interior);

        var clamped = SedanPackageProofGrid.Footprint(new SedanPackageProofCell(0, 0), 2, 5, 5);

        Assert.Equal(9, clamped.Count);
        Assert.Contains(new SedanPackageProofCell(2, 2), clamped);
        Assert.DoesNotContain(new SedanPackageProofCell(2, 3), clamped);
    }

    [Fact]
    public void ProtectedCells_CoversTheFourBilinearNodesAndTheirNeighbourhood()
    {
        var cells = SedanPackageProofGrid.ProtectedCells([(105d, 45d)], 0, 1, 200, 200);

        Assert.Equal(16, cells.Count);
        Assert.Contains(new SedanPackageProofCell(10, 4), cells);
        Assert.Contains(new SedanPackageProofCell(11, 4), cells);
        Assert.Contains(new SedanPackageProofCell(10, 5), cells);
        Assert.Contains(new SedanPackageProofCell(11, 5), cells);
        Assert.Contains(new SedanPackageProofCell(9, 3), cells);
        Assert.Contains(new SedanPackageProofCell(12, 6), cells);
        Assert.DoesNotContain(new SedanPackageProofCell(8, 4), cells);
        Assert.DoesNotContain(new SedanPackageProofCell(12, 7), cells);
    }

    [Fact]
    public void Diff_ReportsChangedCellsOutsideFootprintAndInsideProtected_WithCountAndMaxDelta()
    {
        var before = new ushort[4, 3];
        var after = new ushort[4, 3];
        after[0, 0] = 5;
        after[1, 1] = 200;
        after[3, 2] = 50;
        var footprint = new HashSet<SedanPackageProofCell> { new(0, 0) };
        var protectedCells = new HashSet<SedanPackageProofCell> { new(1, 1) };

        var diff = SedanPackageProofGrid.Diff(before, after, footprint, protectedCells);

        Assert.Equal(3, diff.ChangedCellCount);
        Assert.Equal(200, diff.MaxDeltaUnits);
        Assert.Equal(new[] { new SedanPackageProofCell(1, 1), new SedanPackageProofCell(3, 2) }, diff.OutsideFootprint);
        Assert.Equal(new[] { new SedanPackageProofCell(1, 1) }, diff.InsideProtected);
    }

    [Fact]
    public void Diff_LatticesWithDifferentDimensions_ThrowsArgumentException()
    {
        var footprint = new HashSet<SedanPackageProofCell>();
        var protectedCells = new HashSet<SedanPackageProofCell>();

        Assert.Throws<ArgumentException>(
            () => SedanPackageProofGrid.Diff(new ushort[4, 3], new ushort[3, 3], footprint, protectedCells));
    }

    [Fact]
    public void HashMembers_KeysBySlashSeparatedRelativePath_AndMatchesAnIndependentSha256()
    {
        var scratch = CreateScratchDirectory();

        try
        {
            var rootFile = Path.Combine(scratch, "manifest.json");
            var nestedFile = Path.Combine(scratch, "layers", "heights_0_0.bin");
            var deeperFile = Path.Combine(scratch, "layers", "deep", "materials_1_0.bin");
            Directory.CreateDirectory(Path.Combine(scratch, "layers", "deep"));
            File.WriteAllBytes(rootFile, [1, 2, 3, 4]);
            File.WriteAllBytes(nestedFile, [5, 6]);
            File.WriteAllBytes(deeperFile, [7]);

            var hashes = SedanPackageProofPackage.HashMembers(scratch);

            Assert.Equal(3, hashes.Count);
            Assert.Equal(Sha256Hex(File.ReadAllBytes(rootFile)), hashes["manifest.json"]);
            Assert.Equal(Sha256Hex(File.ReadAllBytes(nestedFile)), hashes["layers/heights_0_0.bin"]);
            Assert.Equal(Sha256Hex(File.ReadAllBytes(deeperFile)), hashes["layers/deep/materials_1_0.bin"]);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void HashMembers_MissingPackageRoot_ThrowsDirectoryNotFoundException()
    {
        var missing = Path.Combine(Path.GetTempPath(), "opencode", "sedan-package-proof-verifier-tests", Guid.NewGuid().ToString("N"));

        Assert.Throws<DirectoryNotFoundException>(() => SedanPackageProofPackage.HashMembers(missing));
    }

    [Fact]
    public void KeysWithPrefix_FiltersByAnyPrefix_AndSortsOrdinalAscending()
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["layers/masks_0_0.bin"] = "a",
            ["retained/legacy"] = "b",
            ["layers/heights_1_0.bin"] = "c",
            ["layers/heights_0_0.bin"] = "d",
            ["manifest.json"] = "e",
        };

        var keys = SedanPackageProofPackage.KeysWithPrefix(hashes, SedanPackageProofPackage.HeightsPrefix, SedanPackageProofPackage.RetainedPrefix);

        Assert.Equal(new[] { "layers/heights_0_0.bin", "layers/heights_1_0.bin", "retained/legacy" }, keys);
    }

    [Fact]
    public void Classify_SplitsAddedRemovedChanged_AndRoutesChangedKeysByPrefix()
    {
        var before = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["layers/heights_0_0.bin"] = "h1",
            ["layers/materials_0_0.bin"] = "m1",
            ["retained/legacy"] = "r1",
            ["manifest.json"] = "j1",
            ["removed.bin"] = "x1",
        };
        var after = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["layers/heights_0_0.bin"] = "h2",
            ["layers/materials_0_0.bin"] = "m2",
            ["retained/legacy"] = "r2",
            ["manifest.json"] = "j2",
            ["added.bin"] = "a1",
        };

        var changes = SedanPackageProofPackage.Classify(before, after);

        Assert.Equal(new[] { "added.bin" }, changes.Added);
        Assert.Equal(new[] { "removed.bin" }, changes.Removed);
        Assert.Equal(
            new[] { "layers/heights_0_0.bin", "layers/materials_0_0.bin", "manifest.json", "retained/legacy" },
            changes.Changed);
        Assert.Equal(new[] { "layers/materials_0_0.bin" }, changes.ChangedGeneratedOnly);
        Assert.Equal(new[] { "retained/legacy" }, changes.ChangedRetained);
        Assert.Equal(new[] { "layers/heights_0_0.bin" }, changes.ChangedHeights);
        Assert.Equal(new[] { "manifest.json" }, changes.ChangedOther);
    }

    [Fact]
    public void ChunksNear_ReturnsTheContainingChunkAndItsNeighbours()
    {
        var chunks = SedanPackageProofPackage.ChunksNear(1300d, -10d, 1);

        Assert.Equal(9, chunks.Count);
        Assert.Equal((0, -2), chunks[0]);
        Assert.Equal((1, -1), chunks[4]);
        Assert.Equal((2, 0), chunks[8]);
        Assert.Contains((0, 0), chunks);
        Assert.DoesNotContain((3, -1), chunks);
    }

    [Fact]
    public void HeightsChangesWithin_AcceptsKeysOfAllowedChunks_AndRejectsForeignOrUnparseableKeys()
    {
        var allowed = new List<(int Cx, int Cy)> { (0, 0), (1, 2) };

        Assert.True(SedanPackageProofPackage.HeightsChangesWithin(["layers/heights_1_2.bin"], allowed));
        Assert.True(SedanPackageProofPackage.HeightsChangesWithin([], allowed));
        Assert.False(SedanPackageProofPackage.HeightsChangesWithin(["layers/heights_2_1.bin"], allowed));
        Assert.False(SedanPackageProofPackage.HeightsChangesWithin(["layers/heights_x_y.bin"], allowed));
        Assert.False(SedanPackageProofPackage.HeightsChangesWithin(["other/heights_0_0.bin"], allowed));
    }

    [Fact]
    public void SampleImagery_AtPixelCentre_ReturnsTheStoredPixel_AndSouthRowMapsToLastStoredRow()
    {
        var lookup = SingleChunkLookup(CreateFourByFourLayer());

        var southMost = SedanPackageProofPackage.SampleImagery(lookup, "south", 25d, 5d, 1, 40, 3, 6, 0);

        Assert.Equal(2, southMost.GlobalColumn);
        Assert.Equal(0, southMost.GlobalRowFromSouth);
        Assert.Equal(0, southMost.ChunkX);
        Assert.Equal(0, southMost.ChunkY);
        Assert.Equal((40, 3, 6), (southMost.R, southMost.G, southMost.B));
        Assert.Equal((0, 0, 0), (southMost.DeltaR, southMost.DeltaG, southMost.DeltaB));
        Assert.True(southMost.Passed);

        var oneRowNorth = SedanPackageProofPackage.SampleImagery(lookup, "north", 25d, 15d, 1, 30, 2, 4, 0);

        Assert.Equal(1, oneRowNorth.GlobalRowFromSouth);
        Assert.Equal((30, 2, 4), (oneRowNorth.R, oneRowNorth.G, oneRowNorth.B));
    }

    [Fact]
    public void SampleImagery_OffCentre_BlendsTheNeighbouringColumns()
    {
        var lookup = SingleChunkLookup(CreateFourByFourLayer());

        var sample = SedanPackageProofPackage.SampleImagery(lookup, "blend", 27.5d, 5d, 1, 41, 3, 6, 0);

        Assert.Equal(2, sample.GlobalColumn);
        Assert.Equal((41, 3, 6), (sample.R, sample.G, sample.B));
        Assert.True(sample.Passed);
    }

    [Fact]
    public void SampleImagery_SamplePastTheLastChunk_ThrowsInvalidOperationException()
    {
        var lookup = SingleChunkLookup(CreateFourByFourLayer());

        Assert.Throws<InvalidOperationException>(
            () => SedanPackageProofPackage.SampleImagery(lookup, "void", 1285d, 5d, 1, 0, 0, 0, 0));
    }

    [Fact]
    public void SampleImagery_PassedFollowsThePerChannelTolerance_AndDeltasAreSigned()
    {
        var lookup = SingleChunkLookup(CreateFourByFourLayer());

        var within = SedanPackageProofPackage.SampleImagery(lookup, "within", 25d, 5d, 1, 42, 1, 6, 2);

        Assert.Equal(-2, within.DeltaR);
        Assert.Equal(2, within.DeltaG);
        Assert.Equal(0, within.DeltaB);
        Assert.True(within.Passed);

        var outside = SedanPackageProofPackage.SampleImagery(lookup, "outside", 25d, 5d, 1, 38, 3, 6, 1);

        Assert.Equal(2, outside.DeltaR);
        Assert.False(outside.Passed);
    }

    [Fact]
    public void ImageryExtent_SumsWidestLayerPerColumn_TallestPerRow_AndEveryPixels()
    {
        var chunks = new List<Chunk>
        {
            CreateImageryChunk(0, 0, 8, 4),
            CreateImageryChunk(0, 1, 6, 4),
            CreateImageryChunk(1, 1, 4, 6),
            CreateHeightsOnlyChunk(2, 2),
        };

        Assert.Equal((12, 10, 80), SedanPackageProofPackage.ImageryExtent(chunks));
    }

    [Fact]
    public void ImageryExtent_WithoutImagery_ReturnsZeros()
    {
        var chunks = new List<Chunk> { CreateHeightsOnlyChunk(0, 0), CreateHeightsOnlyChunk(1, 0) };

        Assert.Equal((0, 0, 0), SedanPackageProofPackage.ImageryExtent(chunks));
        Assert.Equal((0, 0, 0), SedanPackageProofPackage.ImageryExtent([]));
    }

    [Fact]
    public void Fingerprint_SyntheticImportedPackage_PinsCountsDigestsAndStability_WithNoObjectFacts()
    {
        var scratch = CreateScratchDirectory();

        try
        {
            using var project = B4bImportTestProject.Create();
            var payloadDirectory = Path.Combine(scratch, "payload");
            var import = GeospatialImporter.Run(project.ManifestPath, payloadDirectory);
            Assert.True(import.Success, string.Join(Environment.NewLine, import.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));

            var openBag = new GeoDiagnosticBag();
            using var reader = GeneratedMapPayloadReader.Open(payloadDirectory, openBag);
            Assert.NotNull(reader);

            var conversion = GeneratedMapPackageConverter.Convert(
                reader,
                "VerifierTests",
                Path.Combine(scratch, "package"),
                project.TextureMap,
                null);
            Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

            var package = new PackageReader(conversion.PackageRoot!).Read();
            var fingerprint = SedanPackageProofPackage.Fingerprint(package);

            Assert.Equal(4, fingerprint.ChunkCount);
            Assert.Equal(4, fingerprint.ChunksWithMaterials);
            Assert.Equal(4, fingerprint.ChunksWithMasks);
            Assert.Equal(0, fingerprint.ChunksWithImagery);
            Assert.Equal(4, fingerprint.WaypointCount);
            AssertLowercaseSha256Hex(fingerprint.MaterialsDigest);
            AssertLowercaseSha256Hex(fingerprint.MasksDigest);
            AssertLowercaseSha256Hex(fingerprint.ImageryDigest);
            AssertLowercaseSha256Hex(fingerprint.GeospatialTransformDigest);
            AssertLowercaseSha256Hex(fingerprint.PaletteDigest);
            AssertLowercaseSha256Hex(fingerprint.WaypointsDigest);
            AssertLowercaseSha256Hex(fingerprint.IdentityDigest);
            AssertLowercaseSha256Hex(fingerprint.ProvenanceDigest);

            var reread = new PackageReader(conversion.PackageRoot!).Read();

            Assert.Equal(fingerprint, SedanPackageProofPackage.Fingerprint(reread));
            Assert.Empty(SedanPackageProofPackage.ObjectFacts(package));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void ObjectsOfType_FiltersByExactTypeName()
    {
        var facts = new List<ObjectFact>
        {
            new("o1", "AMedtank", 10d, 20d),
            new("o2", "AMedtankX", 30d, 40d),
            new("o3", "AMedtank", 50d, 60d),
        };

        var filtered = SedanPackageProofPackage.ObjectsOfType(facts, "AMedtank");

        Assert.Equal(2, filtered.Count);
        Assert.Equal(new[] { "o1", "o3" }, filtered.Select(fact => fact.StableId).ToList());
        Assert.Empty(SedanPackageProofPackage.ObjectsOfType(facts, "amedtank"));
    }

    [Fact]
    public void Serialize_ProducesIndentedCamelCaseJson_WithScopeAndEnumNames()
    {
        var json = SedanPackageProofReceipt.Serialize(BuildReceipt());

        Assert.Contains("\"scope\": \"verifier-tests\"", json, StringComparison.Ordinal);
        Assert.Contains("\"allPassed\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"matched\"", json, StringComparison.Ordinal);
        Assert.Contains("\n  \"scope\":", json, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteTo_CreatesTheMissingDirectory_AndWritesExactlyTheSerializedText()
    {
        var scratch = CreateScratchDirectory();

        try
        {
            var receipt = BuildReceipt();
            var directory = Path.Combine(scratch, "nested", "receipt");

            var path = SedanPackageProofReceipt.WriteTo(receipt, directory);

            Assert.Equal(Path.Combine(directory, SedanPackageProofReceipt.FileName), path);
            Assert.Equal(SedanPackageProofReceipt.Serialize(receipt) + "\n", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static string CreateScratchDirectory()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-package-proof-verifier-tests", Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(scratch);

        return scratch;
    }

    private static void WritePinFile(string root, string relativePath, byte[] bytes)
    {
        var path = Path.Combine(root, relativePath);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] BuildArbitraryBytes(int index)
    {
        var bytes = new byte[24];

        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((index * 31) + i);
        }

        return bytes;
    }

    private static ushort[,] BuildLattice(int width, int height)
    {
        var elevations = new ushort[width, height];

        for (var i = 0; i < width; i++)
        {
            for (var j = 0; j < height; j++)
            {
                elevations[i, j] = (ushort)(400 + (13 * i) + (29 * j));
            }
        }

        return elevations;
    }

    private static ImageryLayer CreateFourByFourLayer()
    {
        var rgba = new byte[4 * 4 * 4];

        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                var offset = ((row * 4) + column) * 4;
                rgba[offset] = (byte)((10 * (row + 1)) + (row == 3 && column == 3 ? 4 : 0));
                rgba[offset + 1] = (byte)row;
                rgba[offset + 2] = (byte)(2 * row);
                rgba[offset + 3] = 255;
            }
        }

        return new ImageryLayer(4, 4, rgba);
    }

    private static SedanPackageProofImageryChunkLookup SingleChunkLookup(ImageryLayer layer)
    {
        return (chunkX, chunkY) => chunkX == 0 && chunkY == 0 ? layer : null;
    }

    private static Chunk CreateImageryChunk(int chunkX, int chunkY, int width, int height)
    {
        return new Chunk(
            new ChunkKey(chunkX, chunkY),
            new HeightLayer([0f]),
            null,
            null,
            new ImageryLayer(width, height, new byte[width * height * 4]));
    }

    private static Chunk CreateHeightsOnlyChunk(int chunkX, int chunkY)
    {
        return new Chunk(new ChunkKey(chunkX, chunkY), new HeightLayer([0f]), null, null, null);
    }

    private static SedanPackageProofReceipt BuildReceipt()
    {
        return new SedanPackageProofReceipt
        {
            Scope = "verifier-tests",
            TimestampLocal = "2026-12-03T12:00:00.000-05:00",
            Commit = null,
            ProofRoot = "/proof",
            OperatorRootFileCount = 6,
            OperatorRootUnchanged = true,
            Pins =
            [
                new SedanPackageProofPinCheck("sedan-ign-proof.json", "aa", "aa", SedanPackageProofPinStatus.Matched),
            ],
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            DigestMethod = SedanPackageProofPins.DigestMethod,
            Primaries = SedanPackageProofPins.ExpectedFreeze.PrimaryIds,
            Alternates = SedanPackageProofPins.ExpectedFreeze.AlternateIds,
            Transform = new SedanPackageProofReceipt.ProofTransform(
                1d,
                0d,
                1d,
                500000d,
                6000000d,
                257,
                257,
                0,
                SedanPackageProofGrid.NodeSpacingGameUnits,
                SedanPackageProofGrid.HeightQuantumGameUnits,
                0d),
            Sites = [],
            ImportReportChecks = [],
            Imagery = [],
            Edit = new SedanPackageProofReceipt.ProofEdit("raise", [], 9, 0, 0, 16, 0, 0),
            Stages = ["import"],
            MemberChanges = [],
            Fingerprints = [],
            ObjectCounts = [],
            NotEvaluated = [],
            Limitations = [],
            FailedChecks = [],
            AllPassed = true,
        };
    }

    private static string Sha256Hex(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static void AssertLowercaseSha256Hex(string digest)
    {
        Assert.Equal(64, digest.Length);
        Assert.True(digest.All(IsLowercaseHexDigit), $"'{digest}' is not 64 lowercase hex characters.");
    }

    private static bool IsLowercaseHexDigit(char character)
    {
        return (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f');
    }
}
