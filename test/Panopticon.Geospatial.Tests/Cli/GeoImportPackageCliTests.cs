#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Tests.Payload;
using Panopticon.Geospatial.Tests.Pipeline;
using Panopticon.Tools.GeoImport;
using Xunit;
using MapPropertyValue = Panopticon.Content.Importing.Maps.MapPropertyValue;

namespace Panopticon.Geospatial.Tests.Cli;

/// <summary>
/// In-process `package` verb tests: a payload imported from the synthetic project fixture is
/// converted, and the resulting package is reloaded through the public package reader.
/// </summary>
public class GeoImportPackageCliTests
{
    private static readonly GeoImportCliOptions KnownCatalog = new()
    {
        TerrainTextureCatalogResolver = () => new FixedTerrainTextureCatalog(["GrassType1", "DirtMediumType1", "RockType1", "SandType1"]),
    };

    [Fact]
    public void Package_ImportedPayload_WritesThePackageNamedAfterThePayloadAndExitsZero()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package], standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, errorOut.ToString());
        Assert.True(File.Exists(Path.Combine(package, "manifest.json")));

        var lines = Lines(standardOut);

        Assert.Contains(lines, line => line.StartsWith("package: ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line == "chunks: 1");
        Assert.Equal(6, lines.Count(line => line.StartsWith("limitation: ", StringComparison.Ordinal)));

        var interchange = new PackageReader(package).Read();

        Assert.Equal("payload", interchange.Identity.Name);
        Assert.Single(interchange.Layout.Chunks);
    }

    [Fact]
    public void Package_WithName_UsesTheGivenMapName()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--name", "Custom Map"],
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Equal("Custom Map", new PackageReader(package).Read().Identity.Name);
    }

    [Fact]
    public void Package_UnknownSelectedWaterSource_FailsWithTypedDiagnosticWithoutPublishing()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--water-source", "missing-source"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-026:", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_SelectedWaterSource_WritesNativeTriggerAndProvenanceNotice()
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "water", "--water-source", "hydro-a"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        Assert.Equal(string.Empty, errorOut.ToString());
        var interchange = new PackageReader(package).Read();
        var map = ToNativeMap(interchange);
        Assert.Equal((ushort)4, map.PolygonTriggers!.Version);
        var trigger = Assert.Single(map.PolygonTriggers.Triggers);
        Assert.True(trigger.IsWater);
        Assert.All(trigger.Points, point => Assert.Equal((float)UnitConversionPolicy.ScaleLength(12), point.Z));
        Assert.Contains(Lines(standardOut), line => line.Contains("GEO-PKG-027", StringComparison.Ordinal)
            && line.Contains("method=survey", StringComparison.Ordinal)
            && line.Contains("evidence=operator-evidence", StringComparison.Ordinal)
            && line.Contains("uncertainty=0.2 m", StringComparison.Ordinal)
            && line.Contains("12 m EGM96", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_RepeatedSelectedWaterSource_WritesOneDeterministicTrigger()
    {
        using var first = new CliScratchRoot();
        using var second = new CliScratchRoot();
        StageWaterPayload(first.Root);
        StageWaterPayload(second.Root);
        var firstPackage = Path.Combine(first.Root, "package");
        var secondPackage = Path.Combine(second.Root, "package");
        Assert.Equal(0, RunWaterPackage(first.Root, firstPackage, "hydro-a;hydro-a"));
        Assert.Equal(0, RunWaterPackage(second.Root, secondPackage, "hydro-a"));
        var map = ToNativeMap(new PackageReader(firstPackage).Read());
        Assert.Single(map.PolygonTriggers!.Triggers);
        Assert.Equal(PackageBytes(firstPackage), PackageBytes(secondPackage));
    }

    [Theory]
    [InlineData("hydro;;other")]
    [InlineData("")]
    public void Package_BlankWaterSourceEntry_FailsBeforePublishing(string sourceIds)
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--water-source", sourceIds],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-026:", StringComparison.Ordinal)
            && line.Contains("must not be blank", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("missing-level")]
    [InlineData("wrong-datum")]
    public void Package_InvalidSelectedWaterMetadata_FailsBeforePublishing(string invalidMetadata)
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root, invalidMetadata);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--water-source", "hydro-a"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-025:", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_WaterDepthBelowShaderMinimum_RequiresJustification()
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root, depthMeters: "2.0");
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--water-source", "hydro-a"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-028:", StringComparison.Ordinal)
            && line.Contains("waterDepthJustification", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_WaterDepthBelowShaderMinimum_IsAcceptedWithJustification()
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root, depthMeters: "2.0", depthJustification: "test: shallow channel accepted on purpose");
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--water-source", "hydro-a"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        Assert.Equal(string.Empty, errorOut.ToString());
        var map = ToNativeMap(new PackageReader(package).Read());
        Assert.Single(map.PolygonTriggers!.Triggers);
    }

    [Fact]
    public void Package_WaterOptInCarvesOnlyInsideThePolygon_AndNoOptInIsRepeatable()
    {
        using var scratch = new CliScratchRoot();
        StageWaterPayload(scratch.Root);
        var payload = Path.Combine(scratch.Root, "payload");
        var firstPackage = Path.Combine(scratch.Root, "package-a");
        var secondPackage = Path.Combine(scratch.Root, "package-b");
        var optInPackage = Path.Combine(scratch.Root, "package-water");
        Assert.Equal(0, RunPackage(payload, firstPackage, sourceIds: null));
        Assert.Equal(0, RunPackage(payload, secondPackage, sourceIds: null));

        using var optInStdout = new StringWriter();
        using var optInStderr = new StringWriter();
        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--out", optInPackage, "--name", "water", "--water-source", "hydro-a"],
            optInStdout, optInStderr, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, optInStderr.ToString());
        var lines = Lines(optInStdout);
        Assert.Contains(lines, line => line.Contains("GEO-PKG-027", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("GEO-PKG-029", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("GEO-PKG-031", StringComparison.Ordinal));

        var map = ToNativeMap(new PackageReader(optInPackage).Read());
        var trigger = Assert.Single(map.PolygonTriggers!.Triggers);
        Assert.All(trigger.Points, point => Assert.Equal((float)UnitConversionPolicy.ScaleLength(12), point.Z));

        var first = PackageMembers(firstPackage);
        var second = PackageMembers(secondPackage);
        var optIn = PackageMembers(optInPackage);
        Assert.Equal(first.Keys.ToArray(), second.Keys.ToArray());
        Assert.Equal(
            first.Keys.Append("retained/PolygonTriggers.bin").Order(StringComparer.Ordinal).ToArray(),
            optIn.Keys.ToArray());
        foreach (var member in first.Keys)
        {
            Assert.Equal(first[member], second[member]);
        }

        // Lattice points inside the 10..20 square, in lattice units (spacing 10 game units).
        var carvedLattice = new (int X, int Y)[] { (10, 10), (20, 10), (10, 20), (20, 20) }
            .Select(point => (X: point.X / ChunkLayout.SampleSpacingGameUnits, Y: point.Y / ChunkLayout.SampleSpacingGameUnits))
            .ToArray();
        // Lattice-point target: the carve quantizes 12 - 0.5 = 11.5 onto the resident height grid (step 5/128).
        var expectedCarved = BitConverter.SingleToUInt32Bits(11.484375f);
        var heightFiles = first.Keys.Where(member => member.StartsWith("layers/heights_", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(heightFiles);
        Assert.Equal(heightFiles, optIn.Keys.Where(member => member.StartsWith("layers/heights_", StringComparison.Ordinal)).ToArray());

        var storedAxis = ChunkLayout.StoredPointsPerChunkAxis;
        var expectedIndices = 0;
        foreach (var file in heightFiles)
        {
            var parts = Path.GetFileNameWithoutExtension(file).Split('_');
            var chunkX = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            var chunkY = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            var originX = chunkX * ChunkLayout.IntervalsPerChunk;
            var originY = chunkY * ChunkLayout.IntervalsPerChunk;
            var expected = new HashSet<int>();
            foreach (var (latticeX, latticeY) in carvedLattice)
            {
                var column = latticeX - originX + 1;
                var row = latticeY - originY + 1;
                if (column >= 0 && column < storedAxis && row >= 0 && row < storedAxis)
                {
                    expected.Add((row * storedAxis) + column);
                }
            }

            var baseline = ReadStoredWords(first[file]);
            var carved = ReadStoredWords(optIn[file]);
            Assert.Equal(storedAxis * storedAxis, baseline.Length);
            Assert.Equal(baseline.Length, carved.Length);
            for (var index = 0; index < baseline.Length; index++)
            {
                if (baseline[index] == carved[index])
                {
                    continue;
                }

                Assert.Contains(index, expected);
                Assert.Equal(expectedCarved, carved[index]);
            }

            foreach (var index in expected)
            {
                Assert.Equal(expectedCarved, carved[index]);
            }

            expectedIndices += expected.Count;
        }

        Assert.Equal(carvedLattice.Length, expectedIndices);
    }

    [Fact]
    public void Package_MissingPayloadDirectory_IsAnOperationalFailure()
    {
        using var project = ImportProjectFixture.Create(manifest: false);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(project.Root, "missing"), "--out", package],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.False(Directory.Exists(package));
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_ExistingOutputWithoutForce_IsAnOperationalFailureAndLeavesItUntouched()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "operator.txt"), "operator");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package], standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.Equal("operator", File.ReadAllText(Path.Combine(package, "operator.txt")));
        Assert.False(File.Exists(Path.Combine(package, "manifest.json")));
        Assert.Equal(
            $"package failed: the output {package} already exists; pass --force to replace it",
            Assert.Single(Lines(errorOut)));
    }

    [Fact]
    public void Package_ExistingOutputWithForce_ReplacesItAndExitsZero()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "old.bin"), "old");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--force"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, errorOut.ToString());
        Assert.False(File.Exists(Path.Combine(package, "old.bin")));
        Assert.Single(new PackageReader(package).Read().Layout.Chunks);
    }

    [Fact]
    public void Package_DuplicateSamePartFeatures_PrintsDedupeDiagnosticsAndExitsZero()
    {
        // One source part mapped by two rules into a passability and a buildability feature:
        // the converter merges the provenance entries and the success path must print the
        // informational dedupe diagnostics, not swallow them.
        using var scratch = new CliScratchRoot();
        StageSamePartPayload(scratch.Root, out var stableId);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "dup-part"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, errorOut.ToString());
        Assert.True(File.Exists(Path.Combine(package, MapPackageFormat.ManifestFileName)));

        var lines = Lines(standardOut);

        Assert.Contains(lines, line => line.StartsWith("package: ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line == "chunks: 1");
        Assert.Equal(6, lines.Count(line => line.StartsWith("limitation: ", StringComparison.Ordinal)));
        Assert.Contains(
            lines,
            line => line.StartsWith("diagnostic: ", StringComparison.Ordinal) && line.Contains("GEO-PKG-008", StringComparison.Ordinal) && line.Contains(stableId, StringComparison.Ordinal));
    }

    [Fact]
    public void Package_SkirmishSlots_WriteTheSidesSectionAndThePlayerStarts()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--skirmish", "FactionAmerica:100,100;FactionGLA:300,300"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, errorOut.ToString());

        var lines = Lines(standardOut);
        Assert.Contains(
            lines,
            line => line.StartsWith("diagnostic: ", StringComparison.Ordinal) && line.Contains("GEO-PKG-018", StringComparison.Ordinal) && line.Contains("Player_1_Start", StringComparison.Ordinal));

        var interchange = new PackageReader(package).Read();

        var sidesSection = Assert.Single(interchange.RetainedSections, section => section.SectionName == "SidesList");
        Assert.Equal(3, (int)sidesSection.SectionVersion);

        var objects = interchange.Objects!.Objects;
        var start1 = Assert.Single(objects, placed => placed.StableId == "Player_1_Start");
        var start2 = Assert.Single(objects, placed => placed.StableId == "Player_2_Start");
        Assert.Equal("*Waypoints/Waypoint", start1.Type.Name);
        Assert.Equal("*Waypoints/Waypoint", start2.Type.Name);
        Assert.Equal(100d, start1.X.Value);
        Assert.Equal(100d, start1.Y.Value);
        Assert.Equal(300d, start2.X.Value);
        Assert.Equal(300d, start2.Y.Value);
        Assert.Equal(1, Assert.IsType<MapPropertyValue.IntegerValue>(start1.LegacyProperties["waypointID"]).Value);
        Assert.Equal(2, Assert.IsType<MapPropertyValue.IntegerValue>(start2.LegacyProperties["waypointID"]).Value);
    }

    [Fact]
    public void Package_SkirmishWithUnknownFaction_FailsWithTheTypedDiagnosticBeforePublishing()
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--skirmish", "FactionAmerica:100,100;FactionMars:300,300"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(
            Lines(errorOut),
            line => line.StartsWith("GEO-PKG-017:", StringComparison.Ordinal) && line.Contains("FactionMars", StringComparison.Ordinal) && line.Contains("FactionAmerica, FactionChina, FactionGLA", StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_SkirmishBeyondTheMapExtent_FailsWithTheTypedDiagnosticBeforePublishing()
    {
        // The single-chunk fixture extent is 1280 game units; slot 2 lies outside it.
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--skirmish", "FactionAmerica:100,100;FactionGLA:5000,500"],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(
            Lines(errorOut),
            line => line.StartsWith("GEO-PKG-017:", StringComparison.Ordinal) && line.Contains("outside the map extent", StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData(";;")]
    [InlineData("FactionAmerica")]
    [InlineData("FactionAmerica:100")]
    [InlineData("FactionAmerica:abc,5")]
    [InlineData("FactionAmerica:nan,5")]
    [InlineData("FactionAmerica:-5,5")]
    [InlineData("FactionAmerica:0,0;FactionGLA:0,0")]
    public void Package_SkirmishWithMalformedValue_FailsWithTheTypedDiagnosticBeforePublishing(string skirmish)
    {
        using var project = ImportProjectFixture.Create();
        var payload = ImportPayload(project);
        var package = project.OutputPath("package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", payload, "--textures", ShrubTextures(project), "--out", package, "--skirmish", skirmish],
            standardOut,
            errorOut,
            CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-017:", StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_BridgeSource_EmitsOnePairPerTwoPointLineAndSkipsTheRest()
    {
        using var scratch = new CliScratchRoot();
        StageBridgePayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "bridges", "--bridge-source", "bridges;bridges"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        var lines = Lines(standardOut);
        Assert.Contains(lines, line => line.Contains("GEO-PKG-019", StringComparison.Ordinal) && line.Contains("1 bridge pair(s) (2 placed objects)", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("GEO-PKG-020", StringComparison.Ordinal) && line.Contains("bridge-bent", StringComparison.Ordinal));
        var objects = new PackageReader(package).Read().Objects!.Objects;
        Assert.Equal(2, objects.Count);
        Assert.Equal((uint)RoadType.BridgeStart, objects[0].RoadType);
        Assert.Equal((uint)RoadType.BridgeEnd, objects[1].RoadType);
        Assert.All(objects, placed => Assert.Equal(BridgeRule.DefaultBridgeTemplate, placed.Type.Name));
        Assert.Equal((20d, 40d, 60d, 40d), (objects[0].X.Value, objects[0].Y.Value, objects[1].X.Value, objects[1].Y.Value));
    }

    [Fact]
    public void Package_BridgeTemplate_SelectsAVerifiedTemplate()
    {
        using var scratch = new CliScratchRoot();
        StageBridgePayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--bridge-source", "bridges", "--bridge-template", "EuropeanBridge"],
            new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.All(new PackageReader(package).Read().Objects!.Objects, placed => Assert.Equal("EuropeanBridge", placed.Type.Name));
    }

    [Fact]
    public void Package_WithoutBridgeSource_PlacesNoBridgesAndOnlyObjectsDiffer()
    {
        using var scratch = new CliScratchRoot();
        StageBridgePayload(scratch.Root);
        var payload = Path.Combine(scratch.Root, "payload");
        var off = Path.Combine(scratch.Root, "off");
        var on = Path.Combine(scratch.Root, "on");

        Assert.Equal(0, GeoImportCli.Run(["package", "--payload", payload, "--out", off, "--name", "bridges"], new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog));
        Assert.Equal(0, GeoImportCli.Run(["package", "--payload", payload, "--out", on, "--name", "bridges", "--bridge-source", "bridges"], new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog));

        Assert.Empty(new PackageReader(off).Read().Objects?.Objects ?? []);
        var offMembers = PackageMembers(off);
        var onMembers = PackageMembers(on);
        Assert.Equal(offMembers.Keys.Where(name => name.StartsWith("layers/", StringComparison.Ordinal)), onMembers.Keys.Where(name => name.StartsWith("layers/", StringComparison.Ordinal)));
        Assert.All(
            offMembers.Where(pair => pair.Key.StartsWith("layers/", StringComparison.Ordinal)),
            pair => Assert.Equal(pair.Value, onMembers[pair.Key]));
    }

    [Theory]
    [InlineData("missing-source", null, "no features from bridge source(s) missing-source")]
    [InlineData("bridges;;other", null, "must not be blank")]
    [InlineData("", null, "must not be blank")]
    [InlineData("bridges", "NoSuchBridge", "is not one of the verified templates")]
    [InlineData("bridges", "concrete", "is not one of the verified templates")]
    [InlineData(null, "Concrete", "--bridge-template requires --bridge-source")]
    public void Package_InvalidBridgeSelection_FailsWithTypedDiagnosticWithoutPublishing(string? sourceIds, string? template, string expected)
    {
        using var scratch = new CliScratchRoot();
        StageBridgePayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var args = new List<string> { "package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package };
        if (sourceIds is not null)
        {
            args.AddRange(["--bridge-source", sourceIds]);
        }

        if (template is not null)
        {
            args.AddRange(["--bridge-template", template]);
        }

        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(args.ToArray(), standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-032:", StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_RoadSource_EmitsOnePairPerSegmentWithSharedJunctionPositions()
    {
        using var scratch = new CliScratchRoot();
        StageRoadPayload(scratch.Root, "DirtPath1");
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "roads", "--road-source", "roads", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        var lines = Lines(standardOut);
        Assert.Contains(lines, line => line.Contains("GEO-PKG-033", StringComparison.Ordinal) && line.Contains("3 road segment(s) (DirtPath1 1, TwoLaneDarkDotted 2)", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("GEO-PKG-034", StringComparison.Ordinal) && line.Contains("road-point", StringComparison.Ordinal));
        var objects = new PackageReader(package).Read().Objects!.Objects;
        Assert.Equal(6, objects.Count);

        for (var index = 0; index < objects.Count; index += 2)
        {
            Assert.Equal((uint)RoadType.Start, objects[index].RoadType & (uint)RoadType.PrimaryType);
            Assert.Equal((uint)RoadType.End, objects[index + 1].RoadType & (uint)RoadType.PrimaryType);
            Assert.Equal(objects[index].Type.Name, objects[index + 1].Type.Name);
            Assert.Equal(0d, objects[index].Z.Value);
        }

        // road-main has two segments (first Start and last End carry EndCap); road-path is one segment, so both ends carry it.
        Assert.Equal(
            new[]
            {
                (uint)(RoadType.Start | RoadType.EndCap),
                (uint)RoadType.End,
                (uint)RoadType.Start,
                (uint)(RoadType.End | RoadType.EndCap),
                (uint)(RoadType.Start | RoadType.EndCap),
                (uint)(RoadType.End | RoadType.EndCap),
            },
            objects.Select(placed => placed.RoadType).ToArray());

        Assert.Equal(["TwoLaneDarkDotted", "TwoLaneDarkDotted", "DirtPath1"], objects.Where((_, index) => index % 2 == 0).Select(placed => placed.Type.Name));
        Assert.Equal((40d, 40d), (objects[1].X.Value, objects[1].Y.Value));
        Assert.Equal((40d, 40d), (objects[2].X.Value, objects[2].Y.Value));
        Assert.Equal((40d, 40d), (objects[4].X.Value, objects[4].Y.Value));
    }

    [Fact]
    public void Package_WithoutRoadSource_PlacesNoRoadsAndOnlyObjectsDiffer()
    {
        using var scratch = new CliScratchRoot();
        StageRoadPayload(scratch.Root, "DirtPath1");
        var payload = Path.Combine(scratch.Root, "payload");
        var off = Path.Combine(scratch.Root, "off");
        var on = Path.Combine(scratch.Root, "on");

        Assert.Equal(0, GeoImportCli.Run(["package", "--payload", payload, "--out", off, "--name", "roads"], new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog));
        Assert.Equal(0, GeoImportCli.Run(["package", "--payload", payload, "--out", on, "--name", "roads", "--road-source", "roads"], new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog));

        Assert.Empty(new PackageReader(off).Read().Objects?.Objects ?? []);
        Assert.All(new PackageReader(on).Read().Objects!.Objects, placed => Assert.Equal(RoadRule.DefaultRoadTemplate, placed.Type.Name));
        var offMembers = PackageMembers(off);
        var onMembers = PackageMembers(on);
        Assert.Equal(offMembers.Keys.Where(name => name.StartsWith("layers/", StringComparison.Ordinal)), onMembers.Keys.Where(name => name.StartsWith("layers/", StringComparison.Ordinal)));
        Assert.All(
            offMembers.Where(pair => pair.Key.StartsWith("layers/", StringComparison.Ordinal)),
            pair => Assert.Equal(pair.Value, onMembers[pair.Key]));
    }

    [Fact]
    public void Package_RoadFeatureNamingAnUnverifiedTemplate_FailsWithoutPublishing()
    {
        using var scratch = new CliScratchRoot();
        StageRoadPayload(scratch.Root, "dirtpath1");
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--road-source", "roads", "--road-template-attribute", "roadTemplate"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.NotEqual(0, exitCode);
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.Contains("GEO-PKG-035", StringComparison.Ordinal) && line.Contains("'dirtpath1'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("missing-source", null, null, "no features from road source(s) missing-source")]
    [InlineData("roads;;other", null, null, "must not be blank")]
    [InlineData("roads", "NoSuchRoad", null, "is not one of the verified templates")]
    [InlineData("roads", null, " ", "attribute must not be blank")]
    [InlineData(null, "TwoLane", null, "require --road-source")]
    [InlineData(null, null, "roadTemplate", "require --road-source")]
    public void Package_InvalidRoadSelection_FailsWithTypedDiagnosticWithoutPublishing(string? sourceIds, string? template, string? attribute, string expected)
    {
        using var scratch = new CliScratchRoot();
        StageRoadPayload(scratch.Root, "DirtPath1");
        var package = Path.Combine(scratch.Root, "package");
        var args = new List<string> { "package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package };
        if (sourceIds is not null)
        {
            args.AddRange(["--road-source", sourceIds]);
        }

        if (template is not null)
        {
            args.AddRange(["--road-template", template]);
        }

        if (attribute is not null)
        {
            args.AddRange(["--road-template-attribute", attribute]);
        }

        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(args.ToArray(), standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-036:", StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Package_RoadWidthScaleAttribute_CarriesTheScaleOnBothEndsOfScaledRoadsOnly()
    {
        using var scratch = new CliScratchRoot();
        StageScaledRoadPayload(scratch.Root, "0.42");
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "roads", "--road-source", "roads", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate", "--road-width-scale-attribute", "roadWidthScale"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        Assert.Contains(Lines(standardOut), line => line.Contains("GEO-PKG-033", StringComparison.Ordinal) && line.Contains("3 road segment(s) (DirtPath1 1, TwoLaneDarkDotted x0.42 2)", StringComparison.Ordinal));
        var objects = new PackageReader(package).Read().Objects!.Objects;
        Assert.Equal(6, objects.Count);
        Assert.All(objects.Take(4), placed => Assert.Equal(new MapPropertyValue.RealValue(0.42f), Assert.Single(placed.LegacyProperties, pair => pair.Key == "roadWidthScale").Value));
        Assert.All(objects.Skip(4), placed => Assert.Empty(placed.LegacyProperties));
    }

    [Fact]
    public void Package_WithoutRoadWidthScaleAttribute_IgnoresScalesAndMatchesTheUnscaledPackage()
    {
        using var scratch = new CliScratchRoot();
        StageScaledRoadPayload(scratch.Root, "0.42");
        var scaledPayload = Path.Combine(scratch.Root, "payload");
        using var plainScratch = new CliScratchRoot();
        StageRoadPayload(plainScratch.Root, "DirtPath1");
        var plainPayload = Path.Combine(plainScratch.Root, "payload");
        var ignored = Path.Combine(scratch.Root, "ignored");
        var plain = Path.Combine(plainScratch.Root, "plain");

        Assert.Equal(0, RunPackageCli(scaledPayload, ignored, "--road-source", "roads", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate").ExitCode);
        Assert.Equal(0, RunPackageCli(plainPayload, plain, "--road-source", "roads", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate").ExitCode);

        Assert.All(new PackageReader(ignored).Read().Objects!.Objects, placed => Assert.Empty(placed.LegacyProperties));
        Assert.Equal(
            new PackageReader(plain).Read().Objects!.Objects.Select(placed => (placed.StableId, placed.Type.Name, placed.X.Value, placed.Y.Value)),
            new PackageReader(ignored).Read().Objects!.Objects.Select(placed => (placed.StableId, placed.Type.Name, placed.X.Value, placed.Y.Value)));
    }

    [Theory]
    [InlineData("narrow")]
    [InlineData("0")]
    [InlineData("0.05")]
    [InlineData("4.5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void Package_InvalidRoadWidthScale_FailsWithTypedDiagnosticWithoutPublishing(string scale)
    {
        using var scratch = new CliScratchRoot();
        StageScaledRoadPayload(scratch.Root, scale);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--road-source", "roads", "--road-width-scale-attribute", "roadWidthScale"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.NotEqual(0, exitCode);
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.Contains("GEO-PKG-045", StringComparison.Ordinal) && line.Contains($"'{scale}'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "roadWidthScale", "require --road-source")]
    [InlineData("roads", " ", "width scale attribute must not be blank")]
    public void Package_InvalidRoadWidthScaleSelection_FailsWithTypedDiagnosticWithoutPublishing(string? sourceIds, string attribute, string expected)
    {
        using var scratch = new CliScratchRoot();
        StageScaledRoadPayload(scratch.Root, "0.42");
        var package = Path.Combine(scratch.Root, "package");
        var args = new List<string> { "package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--road-width-scale-attribute", attribute };
        if (sourceIds is not null)
        {
            args.AddRange(["--road-source", sourceIds]);
        }

        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(args.ToArray(), standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-036:", StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Package_TerrainOverlayFlags_EmitOverlaysWithMaterialFromTheAttribute()
    {
        using var scratch = new CliScratchRoot();
        StageOverlayPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "overlays", "--terrain-overlay-source", "overlays", "--terrain-overlay-attribute", "material"],
            standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.True(exitCode == 0, errorOut.ToString());
        Assert.Contains(Lines(standardOut), line => line.Contains("GEO-PKG-043", StringComparison.Ordinal) && line.Contains("(dirt 1, rock 1)", StringComparison.Ordinal));
        var overlays = new PackageReader(package).Read().TerrainOverlays!.Overlays;
        Assert.Equal(new[] { "lot-a", "lot-b" }, overlays.Select(overlay => overlay.Id).ToArray());
        Assert.Equal(new[] { "dirt", "rock" }, overlays.Select(overlay => overlay.Material).ToArray());
    }

    [Fact]
    public void Package_WithoutTerrainOverlayFlags_WritesNoOverlays()
    {
        using var scratch = new CliScratchRoot();
        StageOverlayPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");

        var exitCode = GeoImportCli.Run(
            ["package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package, "--name", "overlays"],
            new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        Assert.Null(new PackageReader(package).Read().TerrainOverlays);
    }

    [Theory]
    [InlineData("missing-source", "material", "no features from terrain overlay source(s) missing-source")]
    [InlineData("overlays;;other", "material", "must not be blank")]
    [InlineData("overlays", " ", "attribute must not be blank")]
    [InlineData("overlays", null, "requires --terrain-overlay-attribute")]
    [InlineData(null, "material", "requires --terrain-overlay-source")]
    public void Package_InvalidTerrainOverlaySelection_FailsWithTypedDiagnosticWithoutPublishing(string? sourceIds, string? attribute, string expected)
    {
        using var scratch = new CliScratchRoot();
        StageOverlayPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var args = new List<string> { "package", "--payload", Path.Combine(scratch.Root, "payload"), "--out", package };
        if (sourceIds is not null)
        {
            args.AddRange(["--terrain-overlay-source", sourceIds]);
        }

        if (attribute is not null)
        {
            args.AddRange(["--terrain-overlay-attribute", attribute]);
        }

        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exitCode = GeoImportCli.Run(args.ToArray(), standardOut, errorOut, CancellationToken.None, KnownCatalog);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, standardOut.ToString());
        Assert.False(Directory.Exists(package));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("GEO-PKG-042:", StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(Lines(errorOut), line => line.StartsWith("package failed: ", StringComparison.Ordinal));
    }

    private static void StageOverlayPayload(string root)
    {
        StagePayload(
            root,
            [
                new(GeneratedFeatureKind.Annotation, Box(100d, 100d, 200d, 200d), "overlays", "lot-a", "overlays/lot-a#0", -1, new Dictionary<string, string> { ["material"] = "dirt" }),
                new(GeneratedFeatureKind.Annotation, Box(400d, 400d, 500d, 500d), "overlays", "lot-b", "overlays/lot-b#0", -1, new Dictionary<string, string> { ["material"] = "rock" }),
            ]);
    }

    private static void StageRoadPayload(string root, string pathTemplate)
    {
        StagePayload(
            root,
            [
                new(GeneratedFeatureKind.Annotation, Line((20d, 40d), (40d, 40d), (40d, 40d), (60d, 60d)), "roads", "road-main", "roads/road-main#0", -1),
                new(GeneratedFeatureKind.Annotation, Line((40d, 40d), (40d, 80d)), "roads", "road-path", "roads/road-path#0", -1, new Dictionary<string, string> { ["roadTemplate"] = pathTemplate }),
                new(GeneratedFeatureKind.Annotation, Line((10d, 10d), (10d, 10d)), "roads", "road-point", "roads/road-point#0", -1),
            ]);
    }

    private static void StageScaledRoadPayload(string root, string scale)
    {
        StagePayload(
            root,
            [
                new(GeneratedFeatureKind.Annotation, Line((20d, 40d), (40d, 40d), (40d, 40d), (60d, 60d)), "roads", "road-main", "roads/road-main#0", -1, new Dictionary<string, string> { ["roadWidthScale"] = scale }),
                new(GeneratedFeatureKind.Annotation, Line((40d, 40d), (40d, 80d)), "roads", "road-path", "roads/road-path#0", -1, new Dictionary<string, string> { ["roadTemplate"] = "DirtPath1" }),
                new(GeneratedFeatureKind.Annotation, Line((10d, 10d), (10d, 10d)), "roads", "road-point", "roads/road-point#0", -1),
            ]);
    }

    private static void StageBridgePayload(string root)
    {
        StagePayload(
            root,
            [
                new(GeneratedFeatureKind.Annotation, Line((20d, 40d), (60d, 40d)), "bridges", "bridge-straight", "bridges/bridge-straight#0", -1),
                new(GeneratedFeatureKind.Annotation, Line((20d, 80d), (40d, 90d), (60d, 80d)), "bridges", "bridge-bent", "bridges/bridge-bent#0", -1),
            ]);
    }

    [Fact]
    public void Package_SidewalkSourceBesideRoadSource_AddsOnlyRoadObjectsAndLeavesOtherMembersByteIdentical()
    {
        using var scratch = new CliScratchRoot();
        StageRoadAndSidewalkPayload(scratch.Root);
        var payload = Path.Combine(scratch.Root, "payload");
        var plain = Path.Combine(scratch.Root, "plain");
        var roadsOnly = Path.Combine(scratch.Root, "roads-only");
        var withSidewalks = Path.Combine(scratch.Root, "with-sidewalks");

        var plainRun = RunPackageCli(payload, plain);
        var roadsRun = RunPackageCli(payload, roadsOnly, "--road-source", "roads", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate");
        var sidewalkRun = RunPackageCli(payload, withSidewalks, "--road-source", "roads;sidewalks", "--road-template", "TwoLaneDarkDotted", "--road-template-attribute", "roadTemplate");

        Assert.Equal(0, plainRun.ExitCode);
        Assert.Equal(0, roadsRun.ExitCode);
        Assert.Equal(0, sidewalkRun.ExitCode);

        var summary = Assert.Single(sidewalkRun.Out, line => line.Contains("GEO-PKG-033", StringComparison.Ordinal));
        Assert.Contains("Emitted 6 road segment(s) (", summary, StringComparison.Ordinal);
        const string countsPrefix = "segment(s) (";
        var counts = summary[(summary.IndexOf(countsPrefix, StringComparison.Ordinal) + countsPrefix.Length)..summary.LastIndexOf(')')];
        Assert.Equal(
            new[] { "DirtPath1 1", "Sidewalk 3", "TwoLaneDarkDotted 2" },
            counts.Split(", ").Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(
            sidewalkRun.Out.Concat(sidewalkRun.Error),
            line => line.Contains("GEO-PKG-034", StringComparison.Ordinal) && line.Contains("sidewalks/", StringComparison.Ordinal));

        Assert.Empty(ObjectTypeNames(plain));
        var roadNames = ObjectTypeNames(roadsOnly);
        var sidewalkNames = ObjectTypeNames(withSidewalks);
        Assert.Equal(roadNames.Length + 6, sidewalkNames.Length);
        Assert.Equal(roadNames, sidewalkNames.Take(roadNames.Length));
        Assert.All(sidewalkNames.Skip(roadNames.Length), name => Assert.Equal("Sidewalk", name));

        var plainMembers = PackageMembers(plain);
        var roadMembers = PackageMembers(roadsOnly);
        var sidewalkMembers = PackageMembers(withSidewalks);
        Assert.Equal(plainMembers.Keys, roadMembers.Keys);
        Assert.Equal(roadMembers.Keys, sidewalkMembers.Keys);

        var roadChanged = ChangedMembers(plainMembers, roadMembers);
        var sidewalkChanged = ChangedMembers(roadMembers, sidewalkMembers);
        Assert.Contains("manifest.json", roadChanged);
        Assert.All(sidewalkChanged, name => Assert.Contains(name, roadChanged));

        Assert.All(
            plainMembers.Where(pair => pair.Key.StartsWith("layers/", StringComparison.Ordinal)),
            pair =>
            {
                Assert.Equal(pair.Value, roadMembers[pair.Key]);
                Assert.Equal(pair.Value, sidewalkMembers[pair.Key]);
            });
    }

    private static void StageRoadAndSidewalkPayload(string root)
    {
        StagePayload(
            root,
            [
                new(GeneratedFeatureKind.Annotation, Line((20d, 40d), (40d, 40d), (40d, 40d), (60d, 60d)), "roads", "road-main", "roads/road-main#0", -1),
                new(GeneratedFeatureKind.Annotation, Line((40d, 40d), (40d, 80d)), "roads", "road-path", "roads/road-path#0", -1, new Dictionary<string, string> { ["roadTemplate"] = "DirtPath1" }),
                new(GeneratedFeatureKind.Annotation, Line((10d, 10d), (10d, 10d)), "roads", "road-point", "roads/road-point#0", -1),
                new(GeneratedFeatureKind.Annotation, Line((70d, 20d), (90d, 20d)), "sidewalks", "walk-short", "sidewalks/walk-short#0", -1, new Dictionary<string, string> { ["roadTemplate"] = "Sidewalk" }),
                new(GeneratedFeatureKind.Annotation, Line((70d, 30d), (80d, 30d), (80d, 50d)), "sidewalks", "walk-bent", "sidewalks/walk-bent#0", -1, new Dictionary<string, string> { ["roadTemplate"] = "Sidewalk" }),
            ]);
    }

    private static (int ExitCode, string[] Out, string[] Error) RunPackageCli(string payload, string output, params string[] roadOptions)
    {
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();
        var args = new List<string> { "package", "--payload", payload, "--out", output, "--name", "roads" };
        args.AddRange(roadOptions);

        var exitCode = GeoImportCli.Run(args.ToArray(), standardOut, errorOut, CancellationToken.None, KnownCatalog);
        return (exitCode, Lines(standardOut), Lines(errorOut));
    }

    private static string[] ObjectTypeNames(string package) =>
        new PackageReader(package).Read().Objects?.Objects.Select(placed => placed.Type.Name).ToArray() ?? [];

    private static string[] ChangedMembers(IDictionary<string, byte[]> before, IDictionary<string, byte[]> after) =>
        before.Where(pair => !pair.Value.AsSpan().SequenceEqual(after[pair.Key])).Select(pair => pair.Key).ToArray();

    private static void StagePayload(string root, List<GeneratedFeature> features)
    {
        var payloadRoot = Path.Combine(root, "payload");
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(payloadRoot, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);
        var palette = new MaterialPalette(ReaderTestSupport.PaletteNames);
        var terrain = writer.WriteTerrain(new TerrainChunk(0, 0, ReaderTestSupport.TerrainFromLattice(0, 0)));
        var materials = writer.WriteMaterial(new MaterialChunk(0, 0, palette, ReaderTestSupport.MaterialFromLattice(0, 0)));
        var masks = writer.WriteMask(new TerrainMaskChunk(0, 0, ReaderTestSupport.MaskFromLattice(0, 0)));
        Assert.NotNull(terrain);
        Assert.NotNull(materials);
        Assert.NotNull(masks);

        var descriptors = new List<PayloadChunkDescriptor> { new(0, 0, terrain!, materials!, masks!, null) };
        var metadata = new GeneratedMapPayloadMetadata(
            new PayloadGridDefinition(1, 1, ReaderTestSupport.Transform(), ReaderTestSupport.PlayableArea(1, 1), null, new SlopeThresholds(45d, 15d)),
            palette,
            features,
            ReaderTestSupport.ManifestSha256Hex,
            ReaderTestSupport.Provenance(),
            descriptors);
        var payloadSha256Hex = writer.WriteMetadata(metadata);
        Assert.NotNull(payloadSha256Hex);
        Assert.True(writer.WriteReport(ReaderTestSupport.CleanReport(metadata, payloadSha256Hex!)));
        Assert.True(writer.TryCommit());
    }

    private static GeoPolygon Box(double left, double bottom, double right, double top) =>
        new(Ring((left, bottom), (right, bottom), (right, top), (left, top)));

    private static GeoLineString Line(params (double X, double Y)[] positions) =>
        new(positions.Select(position => new GeoPosition(new Vector2d(position.X, position.Y))));

    private static void StageSamePartPayload(string root, out string stableId)
    {
        var payloadRoot = Path.Combine(root, "payload");

        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(payloadRoot, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);

        var palette = new MaterialPalette(ReaderTestSupport.PaletteNames);
        var terrain = writer.WriteTerrain(new TerrainChunk(0, 0, ReaderTestSupport.TerrainFromLattice(0, 0)));
        var materials = writer.WriteMaterial(new MaterialChunk(0, 0, palette, ReaderTestSupport.MaterialFromLattice(0, 0)));
        var masks = writer.WriteMask(new TerrainMaskChunk(0, 0, ReaderTestSupport.MaskFromLattice(0, 0)));

        Assert.NotNull(terrain);
        Assert.NotNull(materials);
        Assert.NotNull(masks);

        var geometry = new GeoPolygon(Ring(
            (500000d, 6000000d),
            (500010d, 6000000d),
            (500010d, 6000010d),
            (500000d, 6000010d),
            (500000d, 6000000d)));
        stableId = "BATIMENT-0/buildings/BATIMENT-0#0";
        var features = new List<GeneratedFeature>
        {
            new(GeneratedFeatureKind.Passability, geometry, "buildings", "BATIMENT-0", "buildings/BATIMENT-0#0", 0, passable: false),
            new(GeneratedFeatureKind.Buildability, geometry, "buildings", "BATIMENT-0", "buildings/BATIMENT-0#0", 1, buildable: false),
        };
        var descriptors = new List<PayloadChunkDescriptor> { new(0, 0, terrain!, materials!, masks!, null) };
        var metadata = new GeneratedMapPayloadMetadata(
            new PayloadGridDefinition(1, 1, ReaderTestSupport.Transform(), ReaderTestSupport.PlayableArea(1, 1), null, new SlopeThresholds(45d, 15d)),
            palette,
            features,
            ReaderTestSupport.ManifestSha256Hex,
            ReaderTestSupport.Provenance(),
            descriptors);

        var payloadSha256Hex = writer.WriteMetadata(metadata);
        Assert.NotNull(payloadSha256Hex);
        Assert.True(writer.WriteReport(ReaderTestSupport.CleanReport(metadata, payloadSha256Hex!)));
        Assert.True(writer.TryCommit());
    }

    private static void StageWaterPayload(string root, string? invalidMetadata = null, string depthMeters = "6.6", string? depthJustification = null)
    {
        var payloadRoot = Path.Combine(root, "payload");
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(payloadRoot, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);
        var palette = new MaterialPalette(ReaderTestSupport.PaletteNames);
        var terrain = writer.WriteTerrain(new TerrainChunk(0, 0, ReaderTestSupport.TerrainFromLattice(0, 0)));
        var materials = writer.WriteMaterial(new MaterialChunk(0, 0, palette, ReaderTestSupport.MaterialFromLattice(0, 0)));
        var masks = writer.WriteMask(new TerrainMaskChunk(0, 0, ReaderTestSupport.MaskFromLattice(0, 0)));
        Assert.NotNull(terrain);
        Assert.NotNull(materials);
        Assert.NotNull(masks);

        var attributes = new Dictionary<string, string>
        {
            ["waterLevelMeters"] = "12",
            ["waterLevelDatum"] = invalidMetadata == "wrong-datum" ? "NAVD88" : "EGM96",
            ["waterLevelUncertaintyMeters"] = "0.2",
            ["waterLevelMethod"] = "survey",
            ["waterLevelEvidence"] = "operator-evidence",
            ["waterDepthMeters"] = depthMeters,
            ["waterDepthSource"] = "synthetic-test",
        };
        if (depthJustification is not null)
        {
            attributes["waterDepthJustification"] = depthJustification;
        }

        if (invalidMetadata == "missing-level")
        {
            attributes.Remove("waterLevelMeters");
        }

        var geometry = new GeoPolygon(Ring(
            (10d, 10d), (20d, 10d), (20d, 20d),
            (10d, 20d), (10d, 10d)));
        var feature = new GeneratedFeature(
            GeneratedFeatureKind.Water, geometry, "hydro-a", "reach-1", "hydro-a/reach-1#0", -1, attributes);
        var descriptors = new List<PayloadChunkDescriptor> { new(0, 0, terrain!, materials!, masks!, null) };
        var metadata = new GeneratedMapPayloadMetadata(
            new PayloadGridDefinition(1, 1, ReaderTestSupport.Transform(), ReaderTestSupport.PlayableArea(1, 1), null, new SlopeThresholds(45d, 15d)),
            palette,
            [feature],
            ReaderTestSupport.ManifestSha256Hex,
            ReaderTestSupport.Provenance(),
            descriptors);
        var payloadSha256Hex = writer.WriteMetadata(metadata);
        Assert.NotNull(payloadSha256Hex);
        Assert.True(writer.WriteReport(ReaderTestSupport.CleanReport(metadata, payloadSha256Hex!)));
        Assert.True(writer.TryCommit());
    }

    private static int RunWaterPackage(string root, string package, string sourceIds)
    {
        return GeoImportCli.Run(
            ["package", "--payload", Path.Combine(root, "payload"), "--out", package, "--name", "water", "--water-source", sourceIds],
            new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog);
    }

    private static int RunPackage(string payload, string package, string? sourceIds)
    {
        var args = new List<string> { "package", "--payload", payload, "--out", package, "--name", "water" };
        if (sourceIds is not null)
        {
            args.AddRange(["--water-source", sourceIds]);
        }

        return GeoImportCli.Run(args.ToArray(), new StringWriter(), new StringWriter(), CancellationToken.None, KnownCatalog);
    }

    private static SortedDictionary<string, byte[]> PackageMembers(string root) =>
        new(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllBytes), StringComparer.Ordinal);

    private static uint[] ReadStoredWords(byte[] bytes)
    {
        var words = new uint[bytes.Length / sizeof(uint)];
        for (var index = 0; index < words.Length; index++)
        {
            words[index] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * sizeof(uint)));
        }

        return words;
    }

    private static byte[] PackageBytes(string root)
    {
        return File.ReadAllBytes(Path.Combine(root, MapPackageFormat.ManifestFileName))
            .Concat(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => !string.Equals(Path.GetFileName(path), MapPackageFormat.ManifestFileName, StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal)
                .SelectMany(File.ReadAllBytes))
            .ToArray();
    }

    private static MapFile ToNativeMap(Panopticon.Content.Importing.Maps.MapInterchange interchange)
    {
        var method = typeof(MapFile).GetMethod("FromInterchange", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return Assert.IsType<MapFile>(method.Invoke(null, [interchange]));
    }

    private static GeoRing Ring(params (double X, double Y)[] positions)
    {
        var ring = positions.Select(position => new GeoPosition(new Vector2d(position.X, position.Y))).ToList();
        ring.Add(ring[0]);

        return new GeoRing(ring);
    }

    private static string ShrubTextures(ImportProjectFixture project)
    {
        var path = project.OutputPath("textures.json");
        File.WriteAllText(path, "{\"grass\":\"GrassType1\",\"dirt\":\"DirtMediumType1\",\"rock\":\"RockType1\",\"shrub\":\"GrassType1\"}");
        return path;
    }

    private static string ImportPayload(ImportProjectFixture project)
    {
        var payload = project.OutputPath("payload");
        var exitCode = GeoImportCli.Run(
            ["import", "--manifest", project.ManifestPath, "--out", payload],
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None, KnownCatalog);

        Assert.Equal(0, exitCode);
        return payload;
    }

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }

    private static string[] Lines(StringWriter writer)
    {
        return writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private sealed class CliScratchRoot : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "panopticon-package-cli-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
