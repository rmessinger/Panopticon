#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources.Package;

public sealed class MapPackageTerrainOverlayTests
{
    private const string OverlayDiagnosticCode = "terrain-overlay";

    [Fact]
    public void TwoOverlays_OneWithHole_WriteVersionFourAndReadBackExactly()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "overlay-v4");
        var original = BuildModel(overlays: BuildOverlays());

        var write = LegacyMapPackageImporter.Import(original, packageDir);

        Assert.True(write.Success, string.Join("; ", write.Diagnostics));
        var manifest = ReadManifest(packageDir);
        Assert.Equal(MapPackageFormat.TerrainOverlayPackageVersion, manifest.PackageVersion);
        Assert.NotNull(manifest.TerrainOverlays);
        Assert.Equal(2, manifest.TerrainOverlays!.Count);

        var reloaded = new PackageReader(packageDir).Read();

        Assert.NotNull(reloaded.TerrainOverlays);
        AssertOverlaysEqual(original.TerrainOverlays!, reloaded.TerrainOverlays!);
    }

    [Fact]
    public void BuildingsAndOverlays_KeepBothLayers()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "buildings-and-overlays");
        var original = BuildModel(buildings: BuildBuildingLayer(), overlays: BuildOverlays());

        var write = LegacyMapPackageImporter.Import(original, packageDir);

        Assert.True(write.Success, string.Join("; ", write.Diagnostics));
        Assert.Equal(MapPackageFormat.TerrainOverlayPackageVersion, ReadManifest(packageDir).PackageVersion);

        var reloaded = new PackageReader(packageDir).Read();

        Assert.NotNull(reloaded.Buildings);
        Assert.Single(reloaded.Buildings!.Buildings);
        Assert.NotNull(reloaded.TerrainOverlays);
        AssertOverlaysEqual(original.TerrainOverlays!, reloaded.TerrainOverlays!);
    }

    [Fact]
    public void WithoutOverlays_ManifestHasNoTerrainOverlaysMember()
    {
        using var scratch = new ScratchRoot();
        var nullPackage = Path.Combine(scratch.Root, "overlay-null");
        var emptyPackage = Path.Combine(scratch.Root, "overlay-empty");

        Assert.True(LegacyMapPackageImporter.Import(BuildModel(), nullPackage).Success);
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(overlays: new TerrainOverlayLayerSet([])), emptyPackage).Success);

        foreach (var packageDir in new[] { nullPackage, emptyPackage })
        {
            var text = File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName));
            Assert.Contains("\"packageVersion\": 1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("terrainOverlays", text, StringComparison.Ordinal);
            Assert.Null(new PackageReader(packageDir).Read().TerrainOverlays);
        }
    }

    [Fact]
    public void WithOverlays_TerrainOverlaysMemberFollowsBuildings()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "member-order");

        Assert.True(LegacyMapPackageImporter.Import(BuildModel(buildings: BuildBuildingLayer(), overlays: BuildOverlays()), packageDir).Success);

        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)))!.AsObject();
        var keys = root.Select(pair => pair.Key).ToList();

        Assert.Contains("buildings", keys);
        Assert.Contains("terrainOverlays", keys);
        Assert.True(keys.IndexOf("buildings") < keys.IndexOf("terrainOverlays"));
    }

    [Fact]
    public void OverlaysUnderVersionThree_FailManifestValidationWithVersionDiagnostic()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "overlay-v3");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(overlays: BuildOverlays()), packageDir).Success);

        var text = WithPackageVersion(packageDir, MapPackageFormat.BuildingPackageVersion);
        var (manifest, diagnostics) = MapPackageManifestJson.ParseAndValidate(text);

        Assert.NotNull(manifest);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.PackageVersion && diagnostic.Message.Contains("carries terrain overlays", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildingsAndVectorsUnderVersionFour_AreAccepted()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "v4-buildings-vectors");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(buildings: BuildBuildingLayer(), vectors: BuildVectorLayers()), packageDir).Success);

        var text = WithPackageVersion(packageDir, MapPackageFormat.TerrainOverlayPackageVersion);
        var (manifest, diagnostics) = MapPackageManifestJson.ParseAndValidate(text);

        Assert.NotNull(manifest);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void TextureMember_FollowsHolesAndRoundTrips()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "texture-member");
        var original = BuildModel(overlays: BuildOverlays());

        Assert.True(LegacyMapPackageImporter.Import(original, packageDir).Success);

        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)))!.AsObject();
        var lot = root["terrainOverlays"]!.AsArray()[0]!.AsObject();
        var keys = lot.Select(pair => pair.Key).ToList();
        Assert.Equal("ConcreteType3", lot["texture"]!.GetValue<string>());
        Assert.True(keys.IndexOf("holes") < keys.IndexOf("texture"));
        Assert.Contains("\"texture\": \"ConcreteType3\"", File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)), StringComparison.Ordinal);

        var reloaded = new PackageReader(packageDir).Read().TerrainOverlays!.Overlays;
        Assert.Equal("ConcreteType3", reloaded[0].Texture);
        Assert.Equal("ConcreteType6", reloaded[1].Texture);
    }

    [Fact]
    public void BlankTexture_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with { Texture = " " });
    }

    [Fact]
    public void MissingTexture_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with { Texture = null });
    }

    [Fact]
    public void BlankId_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with { Id = " " });
    }

    [Fact]
    public void BlankMaterial_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with { Material = string.Empty });
    }

    [Fact]
    public void DuplicateIds_FailStructuralValidation()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "duplicate-id");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(overlays: BuildOverlays()), packageDir).Success);
        var manifest = ReadManifest(packageDir);
        var first = manifest.TerrainOverlays!.First();
        var duplicated = manifest with { TerrainOverlays = [first, first with { SourceId = "other-source" }] };

        AssertRejected(duplicated);
    }

    [Fact]
    public void TwoPointOuterRing_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with
        {
            Outer = [new MapPackageTerrainOverlayPosition(0d, 0d), new MapPackageTerrainOverlayPosition(10d, 0d)],
        });
    }

    [Fact]
    public void TwoPointHole_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with
        {
            Holes = [[new MapPackageTerrainOverlayPosition(2d, 2d), new MapPackageTerrainOverlayPosition(4d, 2d)]],
        });
    }

    [Fact]
    public void NotANumberCoordinate_FailsStructuralValidation()
    {
        AssertStructuralRejection(overlay => overlay with
        {
            Outer = [new MapPackageTerrainOverlayPosition(double.NaN, 0d), new MapPackageTerrainOverlayPosition(10d, 0d), new MapPackageTerrainOverlayPosition(10d, 10d)],
        });
    }

    [Fact]
    public void MaterialMissingFromPalette_FailsInterchangeValidation()
    {
        var overlays = new TerrainOverlayLayerSet(
        [
            new TerrainOverlay(
                "lot-0",
                "parking-lots",
                "asphalt",
                [
                    new TerrainOverlayPosition(0d, 0d),
                    new TerrainOverlayPosition(10d, 0d),
                    new TerrainOverlayPosition(10d, 10d),
                ]),
        ]);

        var diagnostics = MapInterchangeValidator.Validate(BuildModel(overlays: overlays));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == OverlayDiagnosticCode);
    }

    [Fact]
    public void SameManifestSerializedTwice_ProducesIdenticalText()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "serialize-twice");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(buildings: BuildBuildingLayer(), overlays: BuildOverlays()), packageDir).Success);
        var manifest = ReadManifest(packageDir);

        var first = MapPackageManifestJson.Serialize(manifest);
        var second = MapPackageManifestJson.Serialize(manifest);

        Assert.Equal(first, second);
        Assert.Equal(File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)), first);
    }

    private static void AssertStructuralRejection(Func<MapPackageTerrainOverlay, MapPackageTerrainOverlay> mutate)
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "structural");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(overlays: BuildOverlays()), packageDir).Success);
        var manifest = ReadManifest(packageDir);
        var mutated = manifest with { TerrainOverlays = [mutate(manifest.TerrainOverlays![0]), manifest.TerrainOverlays[1]] };

        AssertRejected(mutated);
    }

    private static void AssertRejected(MapPackageManifest manifest)
    {
        var diagnostics = MapPackageManifestValidator.Validate(manifest);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == OverlayDiagnosticCode);
    }

    private static string WithPackageVersion(string packageDir, int version)
    {
        var manifestPath = Path.Combine(packageDir, MapPackageFormat.ManifestFileName);
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        root["packageVersion"] = JsonValue.Create(version);
        var text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(manifestPath, text);

        return text;
    }

    private static TerrainOverlayLayerSet BuildOverlays()
    {
        var lot = new TerrainOverlay(
            "lot-0",
            "parking-lots",
            "parking",
            [
                new TerrainOverlayPosition(500d, 600d),
                new TerrainOverlayPosition(900d, 600d),
                new TerrainOverlayPosition(900d, 1000d),
                new TerrainOverlayPosition(500d, 1000d),
            ],
            [
                [
                    new TerrainOverlayPosition(600d, 700d),
                    new TerrainOverlayPosition(800d, 700d),
                    new TerrainOverlayPosition(800d, 900d),
                    new TerrainOverlayPosition(600d, 900d),
                ],
            ],
            texture: "ConcreteType3");

        var square = new TerrainOverlay(
            "square-0",
            "pedestrian-squares",
            "pedestrian",
            [
                new TerrainOverlayPosition(1200d, 300d),
                new TerrainOverlayPosition(1400d, 300d),
                new TerrainOverlayPosition(1300d, 480.5d),
            ],
            texture: "ConcreteType6");

        return new TerrainOverlayLayerSet([lot, square]);
    }

    private static VectorLayerSet BuildVectorLayers() =>
        new(
        [
            new VectorFeature(
                "tree-0/tree-0#0",
                "vectors",
                "ObjectCandidate",
                -1,
                new Dictionary<string, string>(),
                null,
                null,
                null,
                new VectorPointGeometry(new VectorPosition(500512d, 6000512d, 4.25d))),
        ]);

    private static BuildingLayerSet BuildBuildingLayer()
    {
        var footprint = new VectorPolygonGeometry(
            new VectorRing(
            [
                new VectorPosition(0d, 0d, null),
                new VectorPosition(4d, 0d, null),
                new VectorPosition(4d, 4d, null),
                new VectorPosition(0d, 4d, null),
                new VectorPosition(0d, 0d, null),
            ]),
            []);

        var building = new GeneratedBuilding(
            "osm-way-1",
            "bldg-0",
            new Dictionary<string, string> { ["building"] = "yes" },
            12d,
            "SourceAttribute",
            12d,
            "Flat",
            null,
            1,
            "FootprintMedian",
            0d,
            2d,
            0.5d,
            0d,
            12d,
            [new BuildingPart("part-0", footprint, 0, 0)]);

        var segment = new BuildingMeshSegment(
            1,
            [
                new BuildingVertex(0d, 0d, 0d, 0d, 0d, 1d),
                new BuildingVertex(4d, 0d, 0d, 0d, 0d, 1d),
                new BuildingVertex(4d, 4d, 0d, 0d, 0d, 1d),
                new BuildingVertex(0d, 4d, 0d, 0d, 0d, 1d),
            ],
            [0u, 1u, 2u, 0u, 2u, 3u],
            0d,
            0d,
            0d,
            4d,
            4d,
            0d);

        return new BuildingLayerSet([building], [new BuildingMeshChunk(0, 0, [segment])]);
    }

    private static MapInterchange BuildModel(
        BuildingLayerSet? buildings = null,
        VectorLayerSet? vectors = null,
        TerrainOverlayLayerSet? overlays = null)
    {
        const int latticePoints = 129;
        const int storedExtent = latticePoints + 2;

        var heights = new float[storedExtent * storedExtent];

        for (var i = 0; i < heights.Length; i++)
        {
            heights[i] = 25.0f + (i * 0.125f);
        }

        var chunk = new Chunk(new ChunkKey(0, 0), new HeightLayer(heights), null, null, null);

        var layout = new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            latticePoints,
            latticePoints,
            1,
            1,
            6,
            null!,
            MapNodataPolicy.Fail,
            3,
            latticePoints * latticePoints,
            [new MapTerrainBorder(0, 0, latticePoints - 1, latticePoints - 1)],
            [chunk]);

        var palette = new BlendModel(
        [
            new MaterialPaletteEntry(0, "parking", new AssetReference("terrain", "parking")),
            new MaterialPaletteEntry(1, "pedestrian", new AssetReference("terrain", "pedestrian")),
        ]);

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("TerrainOverlayMap", MapSourceKind.Generated, null),
            layout,
            palette,
            null,
            null,
            new Provenance(null, [], []),
            new ImportReport([], [], 0, 0, []),
            [],
            vectorLayers: vectors,
            buildings: buildings,
            terrainOverlays: overlays);
    }

    private static MapPackageManifest ReadManifest(string packageDir)
    {
        var (manifest, diagnostics) = MapPackageManifestJson.ParseAndValidate(File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)));
        Assert.Empty(diagnostics);

        return manifest!;
    }

    private static void AssertOverlaysEqual(TerrainOverlayLayerSet expected, TerrainOverlayLayerSet actual)
    {
        Assert.Equal(expected.Overlays.Count, actual.Overlays.Count);

        for (var index = 0; index < expected.Overlays.Count; index++)
        {
            var left = expected.Overlays[index];
            var right = actual.Overlays[index];

            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.SourceId, right.SourceId);
            Assert.Equal(left.Material, right.Material);
            Assert.Equal(left.Texture, right.Texture);
            Assert.Equal(RingText(left.OuterRing), RingText(right.OuterRing));
            Assert.Equal(
                string.Join("|", (left.InnerRings ?? []).Select(RingText)),
                string.Join("|", (right.InnerRings ?? []).Select(RingText)));
        }
    }

    private static string RingText(IReadOnlyList<TerrainOverlayPosition> ring) =>
        string.Join(";", ring.Select(p => Bits(p.X) + " " + Bits(p.Y)));

    // Bit patterns keep the comparison exact.
    private static string Bits(double value) => BitConverter.DoubleToInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    private sealed class ScratchRoot : IDisposable
    {
        public ScratchRoot()
        {
            Root = Path.Combine(Path.GetTempPath(), "PanopticonTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
