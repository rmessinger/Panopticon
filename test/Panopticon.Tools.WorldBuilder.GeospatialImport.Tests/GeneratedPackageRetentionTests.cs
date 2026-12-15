using System.Numerics;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Tools.WorldBuilder.Core;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves import-scoped retention: an imported generated document saved with Save As
/// Package after the temporary package is gone re-emits every generated-only member
/// byte-identical, keeps compatible edits, fails closed before touching the target on
/// conflicting edits, refuses legacy Save As, and an ordinary package open retains what the
/// package carries while plain packages stay plain.
/// </summary>
public sealed class GeneratedPackageRetentionTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "GeneratedPackageRetentionTests-" + Guid.NewGuid().ToString("N"));

    private readonly ITestOutputHelper _output;

    public GeneratedPackageRetentionTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public void Dispose()
    {
        RestoreDirectoryPermissions(_scratchRoot);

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

        _fixture.Dispose();
    }

    [Fact]
    public void CapturedGeneratedContent_RetainsBuildingTextures()
    {
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "texture-retention")).Document!;
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var map = new PackageReader(reference).Read();
        var buildingLayer = map.Buildings!;
        var file = new BuildingTextureFile("base", "buildings/textures/base", "rgba8", 1, 1, [1, 2, 3, 4]);
        var binding = new BuildingTextureBinding(0, "base", 2.5);
        var interchange = map with
        {
            Buildings = new BuildingLayerSet(buildingLayer.Buildings, buildingLayer.MeshChunks, new BuildingTextureSet([file], [binding])),
        };

        var captured = GeneratedPackageContent.Capture(interchange, document.MapFile)!;
        var rebuilt = interchange with { Buildings = null };
        var applied = captured.ApplyTo(rebuilt);

        Assert.Equal(binding, Assert.Single(applied.Buildings!.Textures!.Bindings));
        Assert.Equal(file.Bytes, Assert.Single(applied.Buildings.Textures.Files).Bytes);
    }

    [Fact]
    public void CapturedGeneratedContent_RetainsTerrainOverlays()
    {
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "overlay-retention")).Document!;
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var map = new PackageReader(reference).Read();
        var overlays = new TerrainOverlayLayerSet(
        [
            new TerrainOverlay(
                "lot-0",
                "parking-lots",
                map.Blend.Palette.First().Name,
                [
                    new TerrainOverlayPosition(100d, 100d),
                    new TerrainOverlayPosition(200d, 100d),
                    new TerrainOverlayPosition(200d, 200d),
                ]),
        ]);
        var interchange = map with { TerrainOverlays = overlays };

        var captured = GeneratedPackageContent.Capture(interchange, document.MapFile)!;
        var applied = captured.ApplyTo(interchange with { TerrainOverlays = null });

        Assert.NotNull(applied.TerrainOverlays);
        var overlay = Assert.Single(applied.TerrainOverlays!.Overlays);
        Assert.Equal("lot-0", overlay.Id);
        Assert.Equal(overlays.Overlays[0].Material, overlay.Material);
        Assert.Equal(3, overlay.OuterRing.Count);
    }

    [Fact]
    public void CapturedGeneratedContent_RetainsBuildingMeshRangesByteIdentical()
    {
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "mesh-range-retention")).Document!;
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var map = new PackageReader(reference).Read();
        var buildingLayer = map.Buildings!;
        var parts = buildingLayer.Buildings.SelectMany(building => building.Parts).ToArray();
        Assert.NotEmpty(parts);
        Assert.All(parts, part => Assert.NotNull(part.MeshRanges));

        var captured = GeneratedPackageContent.Capture(map, document.MapFile)!;
        var applied = captured.ApplyTo(map with { Buildings = null }).Buildings!;

        Assert.True(MapPackageBuildingCodec.SerializeMetadata(buildingLayer.Buildings, MapPackageBuildingCodec.SerializeStructureSidecar(buildingLayer.Buildings)).AsSpan()
            .SequenceEqual(MapPackageBuildingCodec.SerializeMetadata(applied.Buildings, MapPackageBuildingCodec.SerializeStructureSidecar(applied.Buildings))));
        Assert.Equal(buildingLayer.MeshChunks.Count, applied.MeshChunks.Count);

        for (var chunk = 0; chunk < buildingLayer.MeshChunks.Count; chunk++)
        {
            Assert.True(MapPackageBuildingCodec.EncodeMesh(buildingLayer.MeshChunks[chunk]).AsSpan()
                .SequenceEqual(MapPackageBuildingCodec.EncodeMesh(applied.MeshChunks[chunk])));
        }
    }

    [Fact]
    public void InterchangeWithoutPackageOnlyData_CapturesNull()
    {
        var plainPackage = Path.Combine(_scratchRoot, "plain-capture");
        var plain = NewMapFactory.Create(new NewMapParameters
        {
            PlayableWidth = 30,
            PlayableHeight = 30,
            InitialHeight = 10,
            BorderWidth = 6,
        });
        plain.SaveAsPackage(plainPackage);

        var plainEditor = EditorMap.OpenPackage(plainPackage);

        Assert.Null(GeneratedPackageContent.Capture(new PackageReader(plainPackage).Read(), plainEditor.MapFile));
    }

    [Fact]
    public void SaveAsPackage_AfterTempCleanup_ReemitsEveryGeneratedMember_IdenticalAssetHashes()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var tempRoot = Path.Combine(_scratchRoot, "temp");
        var document = GeneratedPackageParity.ImportDocument(_fixture, tempRoot).Document!;
        Assert.False(Directory.Exists(tempRoot));

        var saved = Path.Combine(_scratchRoot, "saved");
        document.SaveAsPackage(saved);

        Assert.False(document.IsDirty);
        Assert.Equal(saved, document.FilePath);

        var referenceHashes = PackageAssetHashes.Compute(reference);
        var savedHashes = PackageAssetHashes.Compute(saved);

        _output.WriteLine($"heights parity: {HeightsParity(referenceHashes, savedHashes)}");
        _output.WriteLine($"retained parity: {RetainedParity(referenceHashes, savedHashes)}");

        var referenceGeneratedKeys = PackageAssetHashes.KeysWithPrefix(referenceHashes, PackageAssetHashes.GeneratedOnlyPrefixes);
        Assert.Equal(referenceGeneratedKeys, PackageAssetHashes.KeysWithPrefix(savedHashes, PackageAssetHashes.GeneratedOnlyPrefixes));
        GeneratedPackageParity.AssertSameHashes(referenceHashes, savedHashes, referenceGeneratedKeys, "generated-only");

        GeneratedPackageParity.AssertRetainedMembers(referenceHashes, savedHashes, "retained");
    }

    [Fact]
    public void SaveAsPackage_AfterTempCleanup_FreshPackageReaderCarriesTypedPayload()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var saved = Path.Combine(_scratchRoot, "saved");
        document.SaveAsPackage(saved);

        var savedPackage = new PackageReader(saved).Read();
        var referencePackage = new PackageReader(reference).Read();

        Assert.Equal(referencePackage.Layout.Chunks.Count, savedPackage.Layout.Chunks.Count);
        var savedChunksByChunkKey = savedPackage.Layout.Chunks.ToDictionary(chunk => chunk.Key);

        foreach (var referenceChunk in referencePackage.Layout.Chunks)
        {
            var savedChunk = savedChunksByChunkKey[referenceChunk.Key];
            Assert.NotNull(referenceChunk.Materials);
            Assert.NotNull(referenceChunk.Masks);
            Assert.NotNull(referenceChunk.Imagery);
            Assert.NotNull(savedChunk.Materials);
            Assert.NotNull(savedChunk.Masks);
            Assert.NotNull(savedChunk.Imagery);
            Assert.Equal(referenceChunk.Materials.Indices, savedChunk.Materials.Indices);
            Assert.Equal(referenceChunk.Masks.Flags, savedChunk.Masks.Flags);
            Assert.Equal(referenceChunk.Imagery.Rgba, savedChunk.Imagery.Rgba);
            Assert.Equal(referenceChunk.Imagery.Width, savedChunk.Imagery.Width);
            Assert.Equal(referenceChunk.Imagery.Height, savedChunk.Imagery.Height);
        }

        Assert.Equal(referencePackage.Layout.GeospatialTransform, savedPackage.Layout.GeospatialTransform);
        Assert.Equal(referencePackage.Layout.NodataPolicy, savedPackage.Layout.NodataPolicy);
        Assert.Equal(referencePackage.Blend.Palette, savedPackage.Blend.Palette);
        Assert.Equal(referencePackage.VectorLayers!.Features.Count, savedPackage.VectorLayers!.Features.Count);
        Assert.Equal(referencePackage.Buildings!.Buildings.Count, savedPackage.Buildings!.Buildings.Count);
        Assert.Equal(referencePackage.Buildings.MeshChunks.Count, savedPackage.Buildings.MeshChunks.Count);

        var referenceManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(reference, "manifest.json")));
        var savedManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(saved, "manifest.json")));
        Assert.NotNull(referenceManifest);
        Assert.NotNull(savedManifest);

        Assert.True(
            JsonNode.DeepEquals(referenceManifest["layout"]?["geospatialTransform"], savedManifest["layout"]?["geospatialTransform"]),
            "manifest layout.geospatialTransform differs.");
        Assert.True(
            JsonNode.DeepEquals(referenceManifest["layout"]?["nodataPolicy"], savedManifest["layout"]?["nodataPolicy"]),
            "manifest layout.nodataPolicy differs.");
        Assert.True(
            JsonNode.DeepEquals(referenceManifest["layout"]?["sampleSpacing"], savedManifest["layout"]?["sampleSpacing"]),
            "manifest layout.sampleSpacing differs.");
        Assert.True(JsonNode.DeepEquals(referenceManifest["blend"], savedManifest["blend"]), "manifest blend differs.");
        Assert.True(JsonNode.DeepEquals(referenceManifest["provenance"], savedManifest["provenance"]), "manifest provenance differs.");
        Assert.Equal(referenceManifest["identity"]?["name"]?.ToString(), savedManifest["identity"]?["name"]?.ToString());
    }

    [Fact]
    public void SaveAsPackage_AfterCompatibleEdit_KeepsRetainedMembersAndTheEdit()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var border = (int)document.MapFile.HeightMapData.BorderWidth;
        var cellI = 30 + border;
        var cellJ = 30 + border;
        var oldValue = document.MapFile.HeightMapData.Elevations[cellI, cellJ];
        var newValue = (ushort)(oldValue + 7);
        document.UndoStack.Push(new HeightEdit(document, cellI, cellJ, oldValue, newValue));

        var saved = Path.Combine(_scratchRoot, "saved");
        document.SaveAsPackage(saved);

        var reopened = EditorMap.OpenPackage(saved);
        Assert.Equal(newValue, reopened.MapFile.HeightMapData.Elevations[cellI, cellJ]);
        MapEquality.AssertSameMap(EditorMap.OpenPackage(reference), reopened, (cellI, cellJ));
        GeneratedPackageParity.AssertGeneratedMembersIdentical(reference, saved);
        Assert.Equal(2, new PackageReader(saved).Read().Buildings!.Buildings.Count);

        var savedWaypoints = new PackageReader(saved).Read().Waypoints;
        Assert.NotNull(savedWaypoints);
        Assert.Equal(
            new[] { "Player_1_Start", "Player_2_Start" },
            savedWaypoints.Waypoints.Select(waypoint => waypoint.Name).ToArray());
    }

    [Fact]
    public void ConflictingEdits_ThrowBeforeTouchingTarget_SentinelUnchanged()
    {
        GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var destination = Path.Combine(_scratchRoot, "dest");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "sentinel");

        var materialsDocument = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp-materials")).Document!;
        var border = (int)materialsDocument.MapFile.HeightMapData.BorderWidth;
        var tiles = materialsDocument.MapFile.BlendTileData.Tiles;
        var tileValue = tiles[5 + border, 5 + border];
        tiles[5 + border, 5 + border] = tileValue == 0 ? (ushort)1 : (ushort)(tileValue - 1);
        materialsDocument.MarkDirty();
        AssertConflictingSaveRefused(materialsDocument, destination, MapPackageDiagnostic.RetainedMaterialsConflict);

        var masksDocument = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp-masks")).Document!;
        var impassability = masksDocument.MapFile.BlendTileData.Impassability;
        impassability[6 + border, 6 + border] = !impassability[6 + border, 6 + border];
        masksDocument.MarkDirty();
        AssertConflictingSaveRefused(masksDocument, destination, MapPackageDiagnostic.RetainedMasksConflict);

        var heightsDocument = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp-heights")).Document!;
        var conflictingI = 15 + border;
        var conflictingJ = 12 + border;
        var oldValue = heightsDocument.MapFile.HeightMapData.Elevations[conflictingI, conflictingJ];
        heightsDocument.UndoStack.Push(
            new HeightEdit(heightsDocument, conflictingI, conflictingJ, oldValue, (ushort)(oldValue + 11)));
        AssertConflictingSaveRefused(heightsDocument, destination, MapPackageDiagnostic.RetainedBuildingsHeightConflict);
    }

    [Fact]
    public void Undo_AfterConflictingEdit_RestoresSaveabilityWithFullRetention()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var border = (int)document.MapFile.HeightMapData.BorderWidth;
        var conflictingI = 15 + border;
        var conflictingJ = 12 + border;
        var oldValue = document.MapFile.HeightMapData.Elevations[conflictingI, conflictingJ];
        document.UndoStack.Push(
            new HeightEdit(document, conflictingI, conflictingJ, oldValue, (ushort)(oldValue + 11)));

        Assert.Throws<MapImportException>(() => document.SaveAsPackage(Path.Combine(_scratchRoot, "dest")));

        document.UndoStack.Undo();
        var restored = Path.Combine(_scratchRoot, "restored");
        document.SaveAsPackage(restored);

        GeneratedPackageParity.AssertGeneratedMembersIdentical(reference, restored);
        MapEquality.AssertSameMap(EditorMap.OpenPackage(restored), EditorMap.OpenPackage(reference));
    }

    [Fact]
    public void LegacySaveAs_IsRefusedForImportedGeneratedDocument()
    {
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var legacyPath = Path.Combine(_scratchRoot, "legacy.map");

        Assert.Throws<InvalidOperationException>(() => document.SaveAs(legacyPath));

        Assert.False(File.Exists(legacyPath));
        Assert.True(document.IsPackage);
        Assert.Null(document.FilePath);
    }

    [Fact]
    public void RepeatSaves_ProduceIdenticalPackages_NoLoss()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var saved1 = Path.Combine(_scratchRoot, "saved-1");
        var saved2 = Path.Combine(_scratchRoot, "saved-2");
        document.SaveAsPackage(saved1);
        document.SaveAsPackage(saved2);

        var referenceHashes = PackageAssetHashes.Compute(reference);
        var saved1Hashes = PackageAssetHashes.Compute(saved1);
        var saved2Hashes = PackageAssetHashes.Compute(saved2);

        var manifestSaved1 = saved1Hashes["manifest.json"];
        var manifestSaved2 = saved2Hashes["manifest.json"];
        _output.WriteLine(manifestSaved1 == manifestSaved2
            ? "manifest.json repeat-save parity: identical"
            : $"manifest.json differs between repeat saves: {manifestSaved1} vs {manifestSaved2}");

        AssertRepeatSaveHashes(referenceHashes, saved1Hashes, saved2Hashes, PackageAssetHashes.GeneratedOnlyPrefixes, "generated-only");
        GeneratedPackageParity.AssertRetainedMembers(referenceHashes, saved1Hashes, "retained saved-1");
        GeneratedPackageParity.AssertRetainedMembers(referenceHashes, saved2Hashes, "retained saved-2");
        Assert.Equal(
            saved1Hashes[PackageAssetHashes.SidesListRetainedKey],
            saved2Hashes[PackageAssetHashes.SidesListRetainedKey]);
    }

    [Fact]
    public void OrdinaryOpen_RetainsWhatThePackageCarries_AndPlainPackagesStayPlain()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);

        var ordinary = EditorMap.OpenPackage(reference);
        Assert.NotNull(ordinary.PackageContext?.Generated);

        var ordinarySaved = Path.Combine(_scratchRoot, "ordinary-saved");
        ordinary.SaveAsPackage(ordinarySaved);

        GeneratedPackageParity.AssertGeneratedMembersIdentical(reference, ordinarySaved);

        var plain = NewMapFactory.Create(new NewMapParameters
        {
            PlayableWidth = 30,
            PlayableHeight = 30,
            InitialHeight = 10,
            BorderWidth = 6,
        });
        var plainPackage = Path.Combine(_scratchRoot, "plain-package");
        plain.SaveAsPackage(plainPackage);

        var plainReopened = EditorMap.OpenPackage(plainPackage);
        Assert.Null(plainReopened.PackageContext?.Generated);

        var plainSaved = Path.Combine(_scratchRoot, "plain-saved");
        plainReopened.SaveAsPackage(plainSaved);

        var plainHashes = PackageAssetHashes.Compute(plainSaved);
        Assert.DoesNotContain(plainHashes.Keys, key => PackageAssetHashes.GeneratedOnlyPrefixes.Any(key.StartsWith));
    }

    [Fact]
    public void SaveAsPackage_ReemitsTheMappedWaypoints_OfTheImportedPackage()
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var referenceWaypoints = new PackageReader(reference).Read().Waypoints;
        Assert.NotNull(referenceWaypoints);
        Assert.Equal(
            new[] { "Player_1_Start", "Player_2_Start" },
            referenceWaypoints.Waypoints.Select(waypoint => waypoint.Name).ToArray());

        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        var saved = Path.Combine(_scratchRoot, "saved");
        document.SaveAsPackage(saved);

        var savedWaypoints = new PackageReader(saved).Read().Waypoints;
        Assert.NotNull(savedWaypoints);
        Assert.Equal(referenceWaypoints.Waypoints.Count, savedWaypoints.Waypoints.Count);

        for (var index = 0; index < referenceWaypoints.Waypoints.Count; index++)
        {
            Assert.Equal(referenceWaypoints.Waypoints[index].StableId, savedWaypoints.Waypoints[index].StableId);
            Assert.Equal(referenceWaypoints.Waypoints[index].Name, savedWaypoints.Waypoints[index].Name);
            Assert.Equal(referenceWaypoints.Waypoints[index].X, savedWaypoints.Waypoints[index].X);
            Assert.Equal(referenceWaypoints.Waypoints[index].Y, savedWaypoints.Waypoints[index].Y);
        }

        var referenceManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(reference, "manifest.json")));
        var savedManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(saved, "manifest.json")));
        Assert.NotNull(referenceManifest);
        Assert.NotNull(savedManifest);
        Assert.True(
            JsonNode.DeepEquals(referenceManifest["waypoints"], savedManifest["waypoints"]),
            "manifest waypoints differ.");
    }

    [Fact]
    public void EditorAuthoredWaypoint_CoexistsWithRetainedMappedWaypoints()
    {
        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        document.MapFile.ObjectsList.AddObject(
            Panopticon.Scripting.Waypoint.CreateWaypointMapObject(EditorWaypointPosition(document), 1, "Editor_Wp"));
        document.MarkDirty();

        var saved = Path.Combine(_scratchRoot, "saved");
        document.SaveAsPackage(saved);

        var savedWaypoints = new PackageReader(saved).Read().Waypoints;
        Assert.NotNull(savedWaypoints);
        Assert.Equal(3, savedWaypoints.Waypoints.Count);
        Assert.Equal("Editor_Wp", savedWaypoints.Waypoints[0].Name);
        Assert.Equal("Player_1_Start", savedWaypoints.Waypoints[1].Name);
        Assert.Equal("Player_2_Start", savedWaypoints.Waypoints[2].Name);

        var reopened = EditorMap.OpenPackage(saved);
        Assert.Contains(
            reopened.MapFile.ObjectsList.Objects,
            mapObject => mapObject.TypeName == Panopticon.Scripting.Waypoint.ObjectTypeName
                && mapObject.Properties.GetPropOrNull("waypointName")?.Value is string waypointName
                && waypointName == "Editor_Wp");
    }

    [Fact]
    public void EditorWaypointNamedLikeARetainedWaypoint_IsRefusedBeforeWriting()
    {
        GeneratedPackageParity.ReferencePackage(_fixture, _scratchRoot);
        var destination = Path.Combine(_scratchRoot, "dest");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "sentinel");

        var document = GeneratedPackageParity.ImportDocument(_fixture, Path.Combine(_scratchRoot, "temp")).Document!;
        document.MapFile.ObjectsList.AddObject(
            Panopticon.Scripting.Waypoint.CreateWaypointMapObject(EditorWaypointPosition(document), 1, "Player_1_Start"));
        document.MarkDirty();

        var exception = Assert.Throws<MapImportException>(() => document.SaveAsPackage(destination));
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.RetainedWaypointsConflict);
        Assert.Equal("sentinel", File.ReadAllText(Path.Combine(destination, "keep.txt")));
        Assert.Single(Directory.GetFileSystemEntries(destination));

        document.MapFile.ObjectsList.RemoveObject(
            document.MapFile.ObjectsList.Objects.Single(mapObject => mapObject.TypeName == Panopticon.Scripting.Waypoint.ObjectTypeName));
        document.SaveAsPackage(destination);

        var savedWaypoints = new PackageReader(destination).Read().Waypoints;
        Assert.NotNull(savedWaypoints);
        Assert.Equal(
            new[] { "Player_1_Start", "Player_2_Start" },
            savedWaypoints.Waypoints.Select(waypoint => waypoint.Name).ToArray());
    }

    private static Vector3 EditorWaypointPosition(EditorMap document)
    {
        // World coordinates are playable-relative per HeightMap.GetPosition
        // ((sample - border) * HorizontalScale); 50% along the diagonal keeps the probe
        // waypoint clear of the mapped start waypoints and inside the map.
        var borderWidth = document.MapFile.HeightMapData.BorderWidth;
        var playableWidth = document.MapFile.HeightMapData.Width - borderWidth * 2 - 1;
        var playableHeight = document.MapFile.HeightMapData.Height - borderWidth * 2 - 1;
        return new Vector3(
            (uint)Math.Round(0.5 * playableWidth) * Panopticon.Terrain.HeightMap.HorizontalScale,
            (uint)Math.Round(0.5 * playableHeight) * Panopticon.Terrain.HeightMap.HorizontalScale,
            0);
    }

    private static void AssertConflictingSaveRefused(EditorMap document, string destination, string expectedCode)
    {
        var exception = Assert.Throws<MapImportException>(() => document.SaveAsPackage(destination));
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == expectedCode);
        Assert.Equal("sentinel", File.ReadAllText(Path.Combine(destination, "keep.txt")));
        Assert.Single(Directory.GetFileSystemEntries(destination));
        Assert.True(document.IsDirty);
    }

    private static void AssertRepeatSaveHashes(
        IReadOnlyDictionary<string, string> referenceHashes,
        IReadOnlyDictionary<string, string> saved1Hashes,
        IReadOnlyDictionary<string, string> saved2Hashes,
        string[] prefixes,
        string label)
    {
        var referenceKeys = PackageAssetHashes.KeysWithPrefix(referenceHashes, prefixes);
        Assert.Equal(referenceKeys, PackageAssetHashes.KeysWithPrefix(saved1Hashes, prefixes));
        Assert.Equal(referenceKeys, PackageAssetHashes.KeysWithPrefix(saved2Hashes, prefixes));
        GeneratedPackageParity.AssertSameHashes(referenceHashes, saved1Hashes, referenceKeys, $"{label} saved-1");
        GeneratedPackageParity.AssertSameHashes(referenceHashes, saved2Hashes, referenceKeys, $"{label} saved-2");
    }

    private static string HeightsParity(IReadOnlyDictionary<string, string> referenceHashes, IReadOnlyDictionary<string, string> savedHashes)
    {
        var keys = referenceHashes.Keys
            .Where(key => key.StartsWith("layers/heights_", StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var differing = keys
            .Where(key => !savedHashes.TryGetValue(key, out var savedHash) || savedHash != referenceHashes[key])
            .ToList();

        return differing.Count == 0
            ? $"all {keys.Count} layers/heights_*.bin match the reference"
            : $"{differing.Count} of {keys.Count} differ: {string.Join(", ", differing)}";
    }

    private static string RetainedParity(IReadOnlyDictionary<string, string> referenceHashes, IReadOnlyDictionary<string, string> savedHashes)
    {
        var commonKeys = referenceHashes.Keys
            .Where(key => key.StartsWith(PackageAssetHashes.LegacyRetainedPrefix, StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var savedRetainedKeys = savedHashes.Keys
            .Where(key => key.StartsWith(PackageAssetHashes.LegacyRetainedPrefix, StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var commonMatching = commonKeys
            .Where(key => savedHashes.TryGetValue(key, out var savedHash) && savedHash == referenceHashes[key])
            .ToList();

        return $"reference [{string.Join(", ", commonKeys)}] vs saved [{string.Join(", ", savedRetainedKeys)}]; "
            + $"hash-identical common members: [{string.Join(", ", commonMatching)}]";
    }

    private static void RestoreDirectoryPermissions(string root)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(root))
        {
            return;
        }

        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            TrySetMode(directory, mode);
        }

        TrySetMode(root, mode);
    }

    private static void TrySetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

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
