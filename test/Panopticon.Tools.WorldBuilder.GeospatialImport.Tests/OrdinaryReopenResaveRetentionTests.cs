using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Grid;
using Panopticon.Mods.Generals;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// R4 group 6 regression: an ordinary package open (EditorMap.OpenPackage) must engage
/// retained-content retention from the package's own data, so the next Save or Save As
/// Package of a generated geospatial package re-emits every package-only member (per-chunk
/// materials, masks and imagery, the geospatial transform, the nodata policy, the blend
/// palette, vector layers, buildings and their mesh chunks, and the mapped waypoints)
/// instead of rebuilding the interchange from the editor model alone. The starting point
/// deletes the import's source inputs, so nothing can re-derive them; legacy packages and
/// maps stay untouched (control tests), conflicting edits are refused before the target is
/// touched, and the explicit reload path keeps the retention alive.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class OrdinaryReopenResaveRetentionTests : IDisposable
{
    private const string RangerDefinitionName = "AmericaInfantryRanger";

    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    // Open terrain, clear of the fixture buildings (100..220, 100..160) and (1400..1500,
    // 1400..1480), the impassable plaza (1595..2005, 395..805), and the mapped waypoints
    // (1500, 300) and (2300, 900).
    private const float BrushWorldX = 700f;

    private const float BrushWorldY = 500f;

    private const float RangerWorldX = 760f;

    private const float RangerWorldY = 540f;

    private const float SecondBrushWorldX = 500f;

    private const float SecondBrushWorldY = 900f;

    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "OrdinaryReopenResaveRetentionTests-" + Guid.NewGuid().ToString("N"));

    private string? _referencePackage;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratchRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        // The generated-package tests delete the fixture's source inputs as part of the
        // starting point; the fixture's own cleanup must not be invoked twice for them.
        if (Directory.Exists(_fixture.Root))
        {
            _fixture.Dispose();
        }
    }

    [Fact]
    public void OrdinaryReopen_Edits_InPlaceSave_And_SaveAsElsewhere_PreservePackageOnlyMembers_AcrossCycles()
    {
        var (original, snapshot, _) = BuildOriginalPackage();

        // Cycle A: ordinary reopen, one brush edit, one ranger, in-place save.
        var preResaveHashes = PackageAssetHashes.Compute(original);
        var preResaveWaypoints = CaptureWaypointFacts(original);

        var document = EditorMap.OpenPackage(original);

        var heightMapData = document.MapFile.HeightMapData;
        var border = (int)heightMapData.BorderWidth;
        var centreI = (int)(BrushWorldX / ChunkLayout.SampleSpacingGameUnits) + border;
        var centreJ = (int)(BrushWorldY / ChunkLayout.SampleSpacingGameUnits) + border;
        var heightBefore = heightMapData.Elevations[centreI, centreJ];

        ApplyMound(document, CellCentreWorld(centreI, centreJ, border));
        PlaceRanger(document, RangerWorldX, RangerWorldY);

        Assert.True(
            heightMapData.Elevations[centreI, centreJ] != heightBefore,
            "the height brush stroke at the cycle A site changed no cell.");

        document.Save();

        var postResaveHashes = PackageAssetHashes.Compute(original);
        var generatedKeys = PackageAssetHashes.KeysWithPrefix(preResaveHashes, PackageAssetHashes.GeneratedOnlyPrefixes);
        Assert.True(generatedKeys.Count > 0, "the generated package carries no generated-only members.");
        GeneratedPackageParity.AssertSameHashes(preResaveHashes, postResaveHashes, generatedKeys, "cycle A pre-resave generated-only members");
        AssertWaypointFactsPreserved(preResaveWaypoints, original, "cycle A pre-resave mapped waypoints");
        AssertPackageOnlyMembersPreserved(snapshot, original, "cycle A in-place resave");

        AssertOrdinaryOpenEngagesRetention(document, "cycle A open");

        var reopened = EditorMap.OpenPackage(original);
        AssertOrdinaryOpenEngagesRetention(reopened, "cycle A reopen");
        Assert.True(
            reopened.MapFile.HeightMapData.Elevations[centreI, centreJ] > heightBefore,
            $"the cycle A brush centre cell ({centreI}, {centreJ}) was not raised by the in-place resave.");
        Assert.Contains(
            reopened.MapFile.ObjectsList.Objects,
            mapObject => mapObject.TypeName == RangerDefinitionName);
        AssertSameHeights(
            document.MapFile.HeightMapData.Elevations,
            reopened.MapFile.HeightMapData.Elevations,
            "cycle A reopened heights");

        var hashesAfterCycleA = PackageAssetHashes.Compute(original);

        // Cycle B: fresh reopen, a second brush edit at another clear site, Save As Package
        // to a different target.
        var resaved = Path.Combine(_scratchRoot, "resaved-package");
        var secondDocument = EditorMap.OpenPackage(original);
        AssertOrdinaryOpenEngagesRetention(secondDocument, "cycle B open");

        var secondCentreI = (int)(SecondBrushWorldX / ChunkLayout.SampleSpacingGameUnits) + border;
        var secondCentreJ = (int)(SecondBrushWorldY / ChunkLayout.SampleSpacingGameUnits) + border;
        var secondHeightBefore = secondDocument.MapFile.HeightMapData.Elevations[secondCentreI, secondCentreJ];

        ApplyMound(secondDocument, CellCentreWorld(secondCentreI, secondCentreJ, border));

        Assert.True(
            secondDocument.MapFile.HeightMapData.Elevations[secondCentreI, secondCentreJ] != secondHeightBefore,
            "the height brush stroke at the cycle B site changed no cell.");

        secondDocument.SaveAsPackage(resaved);

        AssertPackageOnlyMembersPreserved(original, resaved, "cycle B save as elsewhere");

        var secondReopened = EditorMap.OpenPackage(resaved);
        AssertOrdinaryOpenEngagesRetention(secondReopened, "cycle B reopen");
        Assert.True(
            secondReopened.MapFile.HeightMapData.Elevations[secondCentreI, secondCentreJ] > secondHeightBefore,
            $"the cycle B brush centre cell ({secondCentreI}, {secondCentreJ}) was not raised in the resaved package.");
        AssertSameHeights(
            secondDocument.MapFile.HeightMapData.Elevations,
            secondReopened.MapFile.HeightMapData.Elevations,
            "cycle B reopened heights");

        var hashesAfterCycleBOriginal = PackageAssetHashes.Compute(original);
        var keysAfterCycleA = hashesAfterCycleA.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(keysAfterCycleA, hashesAfterCycleBOriginal.Keys.OrderBy(key => key, StringComparer.Ordinal));
        GeneratedPackageParity.AssertSameHashes(hashesAfterCycleA, hashesAfterCycleBOriginal, keysAfterCycleA, "cycle B leaves original untouched");

        // Cycle C: fresh reopen of the resaved package, no edit, in-place save; the package
        // must be idempotent, in particular the mapped waypoints must not grow.
        var thirdDocument = EditorMap.OpenPackage(resaved);
        AssertOrdinaryOpenEngagesRetention(thirdDocument, "cycle C open");

        var hashesBeforeCycleCSave = PackageAssetHashes.Compute(resaved);
        var waypointCountBeforeCycleCSave = WaypointCount(resaved);

        thirdDocument.Save();

        var hashesAfterCycleCSave = PackageAssetHashes.Compute(resaved);
        var cycleCKeys = hashesBeforeCycleCSave.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(cycleCKeys, hashesAfterCycleCSave.Keys.OrderBy(key => key, StringComparer.Ordinal));
        GeneratedPackageParity.AssertSameHashes(hashesBeforeCycleCSave, hashesAfterCycleCSave, cycleCKeys, "cycle C idempotent in-place resave");
        Assert.Equal(waypointCountBeforeCycleCSave, WaypointCount(resaved));
    }

    [Fact]
    public void OrdinaryReopen_SaveAsPackageToNewDirectory_RetainsBuildingMeshRangesByteIdentical()
    {
        var (original, _, _) = BuildOriginalPackage();
        var originalBuildingsDir = Path.Combine(original, "buildings");
        var originalMetadata = File.ReadAllBytes(Path.Combine(originalBuildingsDir, "buildings.json"));
        var originalMeshNames = Directory.GetFiles(originalBuildingsDir, "chunk-*.bin").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        // Generated layers carry structure, so the document is version 3; its parts still carry meshRanges.
        Assert.Equal(MapPackageBuildingCodec.StructuredDocumentVersion, JsonNode.Parse(originalMetadata)!["version"]!.GetValue<int>());
        Assert.Contains("\"meshRanges\"", Encoding.UTF8.GetString(originalMetadata), StringComparison.Ordinal);
        Assert.NotEmpty(originalMeshNames);

        var reopened = EditorMap.OpenPackage(original);
        var resaved = Path.Combine(_scratchRoot, "mesh-range-resave");
        reopened.SaveAsPackage(resaved);

        var resavedBuildingsDir = Path.Combine(resaved, "buildings");
        var resavedMeshNames = Directory.GetFiles(resavedBuildingsDir, "chunk-*.bin").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(originalMeshNames, resavedMeshNames);
        Assert.True(originalMetadata.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(resavedBuildingsDir, "buildings.json"))), "buildings/buildings.json changed on Save As.");

        foreach (var meshName in originalMeshNames)
        {
            Assert.True(
                File.ReadAllBytes(Path.Combine(originalBuildingsDir, meshName)).AsSpan()
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(resavedBuildingsDir, meshName))),
                $"buildings/{meshName} changed on Save As.");
        }
    }

    [Fact]
    public void OrdinaryReopen_SaveAsPackageToNewDirectory_RetainsBuildingStructureByteIdentical()
    {
        var (original, _, _) = BuildOriginalPackage();
        var originalBuildingsDir = Path.Combine(original, "buildings");
        var originalMetadata = File.ReadAllBytes(Path.Combine(originalBuildingsDir, "buildings.json"));
        var originalMeshNames = Directory.GetFiles(originalBuildingsDir, "chunk-*.bin").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        Assert.Equal(MapPackageBuildingCodec.StructuredDocumentVersion, JsonNode.Parse(originalMetadata)!["version"]!.GetValue<int>());
        Assert.Contains("\"structure\"", Encoding.UTF8.GetString(originalMetadata), StringComparison.Ordinal);
        Assert.NotEmpty(originalMeshNames);

        // Persisted reload by stable id: decoding and re-encoding the metadata reproduces the same bytes.
        var originalSidecar = File.ReadAllBytes(Path.Combine(originalBuildingsDir, "structure.pbs"));
        var reloaded = MapPackageBuildingCodec.DeserializeMetadata(originalMetadata, originalSidecar);
        Assert.True(originalMetadata.AsSpan().SequenceEqual(MapPackageBuildingCodec.SerializeMetadata(reloaded, MapPackageBuildingCodec.SerializeStructureSidecar(reloaded))), "buildings.json does not re-encode identically after reload.");
        Assert.True(originalSidecar.AsSpan().SequenceEqual(MapPackageBuildingCodec.SerializeStructureSidecar(reloaded)), "structure.pbs does not re-encode identically after reload.");
        Assert.All(reloaded.Where(building => building.Structure is not null), building => Assert.Contains(building.Structure!.Sections, section => section.Kind == BuildingSectionKind.Roof));

        var reopened = EditorMap.OpenPackage(original);
        var resaved = Path.Combine(_scratchRoot, "structure-resave");
        reopened.SaveAsPackage(resaved);

        var resavedBuildingsDir = Path.Combine(resaved, "buildings");
        var resavedMeshNames = Directory.GetFiles(resavedBuildingsDir, "chunk-*.bin").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(originalMeshNames, resavedMeshNames);
        Assert.True(originalMetadata.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(resavedBuildingsDir, "buildings.json"))), "buildings/buildings.json changed on Save As.");
        Assert.True(originalSidecar.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(resavedBuildingsDir, "structure.pbs"))), "buildings/structure.pbs changed on Save As.");

        foreach (var meshName in originalMeshNames)
        {
            Assert.True(
                File.ReadAllBytes(Path.Combine(originalBuildingsDir, meshName)).AsSpan()
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(resavedBuildingsDir, meshName))),
                $"buildings/{meshName} changed on Save As.");
        }
    }

    [Fact]
    public void OrdinaryPackageWithoutPackageOnlyData_ReopensAndSavesUnchanged()
    {
        Directory.CreateDirectory(_scratchRoot);

        // The WorldBuilder new-map factory wraps MapFile.CreateEmpty(60, 60, 0, 10) with the
        // skirmish sides and start waypoints a new map ships with; a bare CreateEmpty map's
        // single-player SidesList does not survive the package reopen reconstruction.
        var plain = NewMapFactory.Create(new NewMapParameters
        {
            PlayableWidth = 60,
            PlayableHeight = 60,
            InitialHeight = 10,
            BorderWidth = 0,
        });
        plain.MapFile.ObjectsList.AddObject(
            Panopticon.Scripting.Waypoint.CreateWaypointMapObject(new Vector3(100f * S, 200f * S, 0f), 3, "Start_A"));

        var plainPackage = Path.Combine(_scratchRoot, "plain-package");
        plain.SaveAsPackage(plainPackage);

        var reopened = EditorMap.OpenPackage(plainPackage);
        Assert.True(
            reopened.PackageContext?.Generated is null,
            "an ordinary package of a legacy map carries no generated-only data, so retention must not engage.");

        reopened.Save();

        var controlDirectory = Path.Combine(_scratchRoot, "plain-control");
        MapPackageConverter.SavePackage(reopened.MapFile, controlDirectory, reopened.MapIniContent, reopened.MapStrContent, null);

        // The manifest legitimately differs: the resave stamps the package-open identity
        // (source kind H3Package) where the no-context save stamps the legacy authorship.
        AssertPackageFilesIdenticalExceptManifest(plainPackage, controlDirectory, "plain package resave vs no-context save");

        var waypoints = new PackageReader(plainPackage).Read().Waypoints;
        Assert.NotNull(waypoints);

        var waypointObjects = reopened.MapFile.ObjectsList.Objects
            .Where(mapObject => mapObject.TypeName == Panopticon.Scripting.Waypoint.ObjectTypeName)
            .ToArray();
        Assert.Equal(3, waypointObjects.Length);
        Assert.Equal(waypointObjects.Length, waypoints!.Waypoints.Count);

        Assert.Equal(
            waypointObjects.Select((_, index) => $"wp-{index}").ToArray(),
            waypoints.Waypoints.Select(waypoint => waypoint.StableId).ToArray());
        Assert.True(
            waypoints.Waypoints.Select(waypoint => waypoint.StableId).ToHashSet(StringComparer.Ordinal).Count == waypoints.Waypoints.Count,
            "the saved package carries duplicate waypoint stable IDs.");
        Assert.True(
            waypoints.Waypoints.Select(waypoint => waypoint.Name).ToHashSet(StringComparer.Ordinal).Count == waypoints.Waypoints.Count,
            "the saved package carries duplicate waypoint names.");

        var expectedNames = waypointObjects
            .Select(mapObject => (string)mapObject.Properties.GetPropOrNull("waypointName")!.Value!)
            .ToArray();
        Assert.Equal(expectedNames, waypoints.Waypoints.Select(waypoint => waypoint.Name).ToArray());

        for (var index = 0; index < waypointObjects.Length; index++)
        {
            Assert.Equal((double)waypointObjects[index].LegacyPosition.X, waypoints.Waypoints[index].X.Value);
            Assert.Equal((double)waypointObjects[index].LegacyPosition.Y, waypoints.Waypoints[index].Y.Value);
        }
    }

    [Fact]
    public void LegacyMap_SaveAsPackage_IsUnchangedByRetention()
    {
        Directory.CreateDirectory(_scratchRoot);
        var legacyPath = Path.Combine(_scratchRoot, "legacy-source.map");
        var legacy = EditorMap.Open(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName), legacyPath);
        var savedMapPath = Path.Combine(_scratchRoot, "legacy-saved.map");
        legacy.SaveAs(savedMapPath);

        Assert.Null(legacy.PackageContext);

        var legacyPackage = Path.Combine(_scratchRoot, "legacy-package");
        legacy.SaveAsPackage(legacyPackage);

        Assert.Null(legacy.PackageContext?.Generated);

        // The control directory carries the same leaf name so the no-context save stamps the
        // same manifest identity as the Save As Package target.
        var controlDirectory = Path.Combine(_scratchRoot, "control", "legacy-package");
        MapPackageConverter.SavePackage(legacy.MapFile, controlDirectory, legacy.MapIniContent, legacy.MapStrContent, null);

        var legacyHashes = PackageAssetHashes.Compute(legacyPackage);
        var controlHashes = PackageAssetHashes.Compute(controlDirectory);
        var keys = legacyHashes.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(keys, controlHashes.Keys.OrderBy(key => key, StringComparer.Ordinal));
        GeneratedPackageParity.AssertSameHashes(legacyHashes, controlHashes, keys, "legacy package vs no-context save");
    }

    [Fact]
    public void UnsafeEditsAfterOrdinaryReopen_AreRefusedBeforeTouchingTheTarget()
    {
        var (original, _, _) = BuildOriginalPackage();
        var sentinelPath = Path.Combine(original, "keep.txt");
        File.WriteAllText(sentinelPath, "sentinel");
        var hashesBefore = PackageAssetHashes.Compute(original);

        // (a) a texture tile conflicting with the retained chunk materials.
        var materialsDocument = EditorMap.OpenPackage(original);
        var border = (int)materialsDocument.MapFile.HeightMapData.BorderWidth;
        var tiles = materialsDocument.MapFile.BlendTileData.Tiles;
        var tileValue = tiles[5 + border, 5 + border];
        tiles[5 + border, 5 + border] = tileValue == 0 ? (ushort)1 : (ushort)(tileValue - 1);
        materialsDocument.MarkDirty();

        var materialsException = Assert.Throws<MapImportException>(() => materialsDocument.Save());
        Assert.Contains(
            materialsException.Diagnostics,
            diagnostic => diagnostic.Code == MapPackageDiagnostic.RetainedMaterialsConflict);
        AssertTargetUnchanged(original, sentinelPath, hashesBefore, "conflicting materials save");

        AssertOrdinaryOpenEngagesRetention(materialsDocument, "conflicting materials open");

        // (b) a height edit inside a retained building footprint, on a fresh ordinary reopen.
        var heightsDocument = EditorMap.OpenPackage(original);
        AssertOrdinaryOpenEngagesRetention(heightsDocument, "conflicting heights open");
        var conflictingI = 15 + border;
        var conflictingJ = 12 + border;
        var oldValue = heightsDocument.MapFile.HeightMapData.Elevations[conflictingI, conflictingJ];
        heightsDocument.UndoStack.Push(
            new HeightEdit(heightsDocument, conflictingI, conflictingJ, oldValue, (ushort)(oldValue + 11)));

        var heightsException = Assert.Throws<MapImportException>(() => heightsDocument.Save());
        Assert.Contains(
            heightsException.Diagnostics,
            diagnostic => diagnostic.Code == MapPackageDiagnostic.RetainedBuildingsHeightConflict);
        AssertTargetUnchanged(original, sentinelPath, hashesBefore, "conflicting heights save");

        // No silent lossy legacy export of a generated package after an ordinary reopen.
        var refusedLegacyPath = Path.Combine(_scratchRoot, "refused-legacy.map");
        var legacyDocument = EditorMap.OpenPackage(original);
        AssertOrdinaryOpenEngagesRetention(legacyDocument, "legacy refusal open");
        Assert.Throws<InvalidOperationException>(() => legacyDocument.SaveAs(refusedLegacyPath));
        Assert.False(File.Exists(refusedLegacyPath), "the refused legacy Save As must not create a file.");
    }

    [Fact]
    public void OrdinaryReopen_AttachesNoReport_AndTheExplicitReloadKeepsRetention()
    {
        var (original, snapshot, import) = BuildOriginalPackage();
        var imported = import.Document!;

        var vm = new EditorViewModel();
        vm.CurrentMap = imported;
        Assert.True(vm.AttachImportReport(import, imported));

        var ordinary = EditorMap.OpenPackage(original);
        vm.CurrentMap = ordinary;
        Assert.Null(vm.ImportReport);
        Assert.False(vm.ReportRetainedAcrossReload);

        var retained = EditorMap.OpenPackage(original);
        vm.CurrentMap = retained;
        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);

        // The report was cleared by the ordinary open, so the reload commits without one.
        Assert.Equal(GeospatialImportReloadOutcome.Reloaded, vm.ReloadCurrentPackage(handle!));
        Assert.NotSame(retained, vm.CurrentMap);

        vm.CurrentMap!.Save();
        AssertPackageOnlyMembersPreserved(snapshot, original, "reloaded instance in-place resave");

        AssertOrdinaryOpenEngagesRetention(ordinary, "view-model ordinary open");
        AssertOrdinaryOpenEngagesRetention(retained, "view-model retained open");
        AssertOrdinaryOpenEngagesRetention(vm.CurrentMap!, "reloaded instance");
    }

    /// <summary>
    /// Builds the test's starting point: the converter-output reference package, the import
    /// document's first retained save at <c>original-package</c>, a byte copy of it at
    /// <c>original-snapshot</c> as the expected side, and no source inputs left: the fixture
    /// root is deleted and the import's temporary root is gone, so nothing after this point
    /// can re-derive the package-only members.
    /// </summary>
    private (string Original, string Snapshot, WorldBuilderGeospatialImportResult Import) BuildOriginalPackage()
    {
        Directory.CreateDirectory(_scratchRoot);
        _referencePackage = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);

        var tempRoot = Path.Combine(_scratchRoot, "temp");
        var import = GeneratedPackageParity.ImportDocument(_fixture, tempRoot);
        Assert.False(Directory.Exists(tempRoot), "the import did not remove its temporary root.");

        var original = Path.Combine(_scratchRoot, "original-package");
        import.Document!.SaveAsPackage(original);
        GeneratedPackageParity.AssertGeneratedMembersIdentical(_referencePackage, original);

        var snapshot = Path.Combine(_scratchRoot, "original-snapshot");
        CopyDirectory(original, snapshot);

        Directory.Delete(_fixture.Root, recursive: true);
        Assert.False(Directory.Exists(_fixture.Root), "the fixture source inputs must be gone after the first retained save.");
        Assert.False(Directory.Exists(tempRoot), "the import's temporary root must not exist.");

        return (original, snapshot, import);
    }

    /// <summary>
    /// Package-only member equality between two package directories, each read fresh: per
    /// chunk by ChunkKey the materials, masks and imagery payloads and sizes; the geospatial
    /// transform, nodata policy and sample spacing; the blend palette element by element; the
    /// vector-layer and building layer counts; the mapped waypoint sets one to one; identity
    /// and provenance. The hash-level generated-only and retained-member parity helpers pin
    /// the same two directories (the retained members against the converter-output reference).
    /// </summary>
    private void AssertPackageOnlyMembersPreserved(string expected, string actual, string label)
    {
        var expectedPackage = new PackageReader(expected).Read();
        var actualPackage = new PackageReader(actual).Read();

        Assert.Equal(expectedPackage.Layout.Chunks.Count, actualPackage.Layout.Chunks.Count);
        var actualChunksByChunkKey = actualPackage.Layout.Chunks.ToDictionary(chunk => chunk.Key);

        foreach (var expectedChunk in expectedPackage.Layout.Chunks)
        {
            var actualChunk = actualChunksByChunkKey[expectedChunk.Key];
            Assert.True(
                expectedChunk.Materials is not null,
                $"[{label}] chunk ({expectedChunk.Key.Cx}, {expectedChunk.Key.Cy}) on the expected side carries no Materials layer.");
            Assert.True(
                expectedChunk.Masks is not null,
                $"[{label}] chunk ({expectedChunk.Key.Cx}, {expectedChunk.Key.Cy}) on the expected side carries no Masks layer.");
            Assert.True(
                expectedChunk.Imagery is not null,
                $"[{label}] chunk ({expectedChunk.Key.Cx}, {expectedChunk.Key.Cy}) on the expected side carries no Imagery layer.");
            Assert.True(
                actualChunk.Materials is not null,
                $"[{label}] chunk ({actualChunk.Key.Cx}, {actualChunk.Key.Cy}) on the actual side lost its Materials layer.");
            Assert.True(
                actualChunk.Masks is not null,
                $"[{label}] chunk ({actualChunk.Key.Cx}, {actualChunk.Key.Cy}) on the actual side lost its Masks layer.");
            Assert.True(
                actualChunk.Imagery is not null,
                $"[{label}] chunk ({actualChunk.Key.Cx}, {actualChunk.Key.Cy}) on the actual side lost its Imagery layer.");
            Assert.Equal(expectedChunk.Materials!.Indices, actualChunk.Materials!.Indices);
            Assert.Equal(expectedChunk.Masks!.Flags, actualChunk.Masks!.Flags);
            Assert.Equal(expectedChunk.Imagery!.Rgba, actualChunk.Imagery!.Rgba);
            Assert.Equal(expectedChunk.Imagery.Width, actualChunk.Imagery.Width);
            Assert.Equal(expectedChunk.Imagery.Height, actualChunk.Imagery.Height);
        }

        Assert.Equal(expectedPackage.Layout.GeospatialTransform, actualPackage.Layout.GeospatialTransform);
        Assert.Equal(expectedPackage.Layout.NodataPolicy, actualPackage.Layout.NodataPolicy);
        Assert.Equal(expectedPackage.Layout.SampleSpacing, actualPackage.Layout.SampleSpacing);

        Assert.Equal(expectedPackage.Blend.Palette.Count, actualPackage.Blend.Palette.Count);
        for (var index = 0; index < expectedPackage.Blend.Palette.Count; index++)
        {
            Assert.True(
                expectedPackage.Blend.Palette[index] == actualPackage.Blend.Palette[index],
                $"[{label}] blend palette entry {index} differs.");
        }

        Assert.NotNull(expectedPackage.VectorLayers);
        Assert.NotNull(actualPackage.VectorLayers);
        Assert.Equal(expectedPackage.VectorLayers!.Features.Count, actualPackage.VectorLayers!.Features.Count);

        Assert.NotNull(expectedPackage.Buildings);
        Assert.NotNull(actualPackage.Buildings);
        Assert.Equal(expectedPackage.Buildings!.Buildings.Count, actualPackage.Buildings!.Buildings.Count);
        Assert.Equal(expectedPackage.Buildings.MeshChunks.Count, actualPackage.Buildings.MeshChunks.Count);

        AssertWaypointSetsIdentical(expectedPackage.Waypoints, actualPackage.Waypoints, label);

        Assert.Equal(expectedPackage.Identity, actualPackage.Identity);
        AssertProvenanceIdentical(expectedPackage.Provenance, actualPackage.Provenance, label);

        GeneratedPackageParity.AssertGeneratedOnlyMembersIdentical(expected, actual, label);
        var referenceHashes = PackageAssetHashes.Compute(_referencePackage!);
        GeneratedPackageParity.AssertRetainedMembers(referenceHashes, PackageAssetHashes.Compute(expected), $"{label}: expected side");
        GeneratedPackageParity.AssertRetainedMembers(referenceHashes, PackageAssetHashes.Compute(actual), $"{label}: actual side");
    }

    private static void AssertWaypointSetsIdentical(WaypointSet? expected, WaypointSet? actual, string label)
    {
        Assert.True(expected is not null, $"[{label}] the expected package carries no mapped waypoints.");
        Assert.True(actual is not null, $"[{label}] the actual package carries no mapped waypoints.");
        Assert.Equal(expected!.Waypoints.Count, actual!.Waypoints.Count);

        var actualById = actual.Waypoints.ToDictionary(waypoint => waypoint.StableId);
        Assert.True(
            actualById.Count == actual.Waypoints.Count,
            $"[{label}] the actual package carries duplicate waypoint stable IDs.");

        foreach (var expectedWaypoint in expected.Waypoints)
        {
            Assert.True(
                actualById.TryGetValue(expectedWaypoint.StableId, out var actualWaypoint),
                $"[{label}] the actual package is missing waypoint '{expectedWaypoint.StableId}'.");
            Assert.Equal(expectedWaypoint.Name, actualWaypoint.Name);
            Assert.Equal(expectedWaypoint.X.Value, actualWaypoint.X.Value);
            Assert.Equal(expectedWaypoint.Y.Value, actualWaypoint.Y.Value);
        }
    }

    private static void AssertProvenanceIdentical(Provenance expected, Provenance actual, string label)
    {
        Assert.Equal(expected.SourceSchemaVersion, actual.SourceSchemaVersion);
        Assert.Equal(expected.Sources.Count, actual.Sources.Count);

        for (var index = 0; index < expected.Sources.Count; index++)
        {
            Assert.Equal(expected.Sources[index].Kind, actual.Sources[index].Kind);
            Assert.Equal(expected.Sources[index].Sha256Digests, actual.Sources[index].Sha256Digests);
            Assert.Equal(expected.Sources[index].OriginX, actual.Sources[index].OriginX);
            Assert.Equal(expected.Sources[index].OriginY, actual.Sources[index].OriginY);
        }

        Assert.Equal(expected.GeneratedFeatures.Count, actual.GeneratedFeatures.Count);

        for (var index = 0; index < expected.GeneratedFeatures.Count; index++)
        {
            var expectedFeature = expected.GeneratedFeatures[index];
            var actualFeature = actual.GeneratedFeatures[index];
            Assert.Equal(expectedFeature.StableId, actualFeature.StableId);
            Assert.Equal(expectedFeature.Kind, actualFeature.Kind);
            Assert.Equal(expectedFeature.Attributes.Count, actualFeature.Attributes.Count);

            foreach (var attribute in expectedFeature.Attributes)
            {
                Assert.True(
                    actualFeature.Attributes.TryGetValue(attribute.Key, out var actualValue) && actualValue == attribute.Value,
                    $"[{label}] provenance feature '{expectedFeature.StableId}' attribute '{attribute.Key}' differs.");
            }
        }
    }

    private static void AssertPackageFilesIdenticalExceptManifest(string expected, string actual, string label)
    {
        var expectedHashes = PackageAssetHashes.Compute(expected);
        var actualHashes = PackageAssetHashes.Compute(actual);
        var keys = expectedHashes.Keys
            .Where(key => key != MapPackageFormat.ManifestFileName)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        Assert.True(keys.Count > 0, $"[{label}] the expected package carries no files besides the manifest.");
        Assert.Equal(
            keys,
            actualHashes.Keys
                .Where(key => key != MapPackageFormat.ManifestFileName)
                .OrderBy(key => key, StringComparer.Ordinal));
        GeneratedPackageParity.AssertSameHashes(expectedHashes, actualHashes, keys, label);
    }

    private static void AssertTargetUnchanged(
        string target,
        string sentinelPath,
        IReadOnlyDictionary<string, string> hashesBefore,
        string label)
    {
        Assert.Equal("sentinel", File.ReadAllText(sentinelPath));
        var hashesAfter = PackageAssetHashes.Compute(target);
        var keys = hashesBefore.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(keys, hashesAfter.Keys.OrderBy(key => key, StringComparer.Ordinal));
        GeneratedPackageParity.AssertSameHashes(hashesBefore, hashesAfter, keys, label);
    }

    private static void AssertOrdinaryOpenEngagesRetention(EditorMap document, string label)
    {
        Assert.True(
            document.PackageContext?.Generated is not null,
            $"[{label}] an ordinary package open of a generated package must engage retained-content retention "
            + "(PackageContext.Generated non-null) from the package's own data; the context is null or empty, so the "
            + "next Save or Save As Package rebuilds the interchange from the editor model alone and drops every "
            + "package-only member.");
    }

    private static void AssertSameHeights(ushort[,] expected, ushort[,] actual, string label)
    {
        Assert.Equal(expected.GetLength(0), actual.GetLength(0));
        Assert.Equal(expected.GetLength(1), actual.GetLength(1));

        for (var j = 0; j < expected.GetLength(1); j++)
        {
            for (var i = 0; i < expected.GetLength(0); i++)
            {
                Assert.True(
                    expected[i, j] == actual[i, j],
                    $"[{label}] elevations differ at ({i}, {j}): expected {expected[i, j]}, actual {actual[i, j]}.");
            }
        }
    }

    private static IReadOnlyList<WaypointFact> CaptureWaypointFacts(string package)
    {
        var waypoints = new PackageReader(package).Read().Waypoints;
        Assert.NotNull(waypoints);
        Assert.True(waypoints!.Waypoints.Count > 0, "the package carries no mapped waypoints.");
        return waypoints.Waypoints
            .Select(waypoint => new WaypointFact(waypoint.StableId, waypoint.Name, waypoint.X.Value, waypoint.Y.Value))
            .ToArray();
    }

    private static void AssertWaypointFactsPreserved(IReadOnlyList<WaypointFact> expected, string package, string label)
    {
        var waypoints = new PackageReader(package).Read().Waypoints;
        Assert.NotNull(waypoints);
        Assert.Equal(expected.Count, waypoints!.Waypoints.Count);

        var actualById = waypoints.Waypoints.ToDictionary(waypoint => waypoint.StableId);
        Assert.True(
            actualById.Count == waypoints.Waypoints.Count,
            $"[{label}] the package carries duplicate waypoint stable IDs.");

        foreach (var expectedFact in expected)
        {
            Assert.True(
                actualById.TryGetValue(expectedFact.StableId, out var actualWaypoint),
                $"[{label}] the package is missing waypoint '{expectedFact.StableId}'.");
            Assert.Equal(expectedFact.Name, actualWaypoint.Name);
            Assert.Equal(expectedFact.X, actualWaypoint.X.Value);
            Assert.Equal(expectedFact.Y, actualWaypoint.Y.Value);
        }
    }

    private static int WaypointCount(string package)
    {
        var waypoints = new PackageReader(package).Read().Waypoints;
        Assert.NotNull(waypoints);
        return waypoints!.Waypoints.Count;
    }

    /// <summary>
    /// Runtime world position at the centre of one lattice cell. The fixture sites name lattice
    /// cells in game units; the cell centre keeps the tool's cell assignment clear of the float
    /// rounding of node positions.
    /// </summary>
    private static Vector3 CellCentreWorld(int cellI, int cellJ, int border) => new(
        (cellI - border + 0.5f) * HeightMap.HorizontalScale,
        (cellJ - border + 0.5f) * HeightMap.HorizontalScale,
        0f);

    private static void ApplyMound(EditorMap document, Vector3 world)
    {
        var brush = new HeightBrushTool
        {
            Mode = HeightBrushMode.Mound,
            Brush = { RadiusCells = 5, Strength = 1f, HeightDelta = 40 },
        };
        brush.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, world), document);
        brush.OnPointerUp(PointerEvent(ViewportPointerEventType.Up, world), document);
    }

    private static void PlaceRanger(EditorMap document, float worldX, float worldY)
    {
        var placer = new PlaceObjectTool { SelectedObjectType = RangerDefinitionName };
        placer.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, new Vector3(worldX * S, worldY * S, 0f)), document);
    }

    private static ViewportPointerEvent PointerEvent(ViewportPointerEventType eventType, Vector3 worldPosition) => new()
    {
        Position = new Vector2(worldPosition.X, worldPosition.Y),
        EventType = eventType,
        Button = ViewportMouseButton.Left,
        WorldPosition = worldPosition,
    };

    private static void CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private sealed record WaypointFact(string StableId, string Name, double X, double Y);

    private sealed class HeightEdit(EditorMap map, int i, int j, ushort oldValue, ushort newValue) : IMapEdit
    {
        public void Apply()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = newValue;
            map.MarkDirty();
        }

        public void Revert()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = oldValue;
        }
    }
}
