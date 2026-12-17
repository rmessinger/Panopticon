using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedMapPackageTerrainOverlayTests
{
    private const string MapName = "overlay-map";

    private const string SourceId = "parking-source";

    private const string AttributeName = "material";

    private static readonly IReadOnlyList<TerrainOverlayRule> Rules = [new TerrainOverlayRule(SourceId, AttributeName)];

    [Fact]
    public void WithoutRules_PackageHasNoTerrainOverlayMemberAndIsByteIdenticalAcrossRuns()
    {
        using var first = new PreviewPayloadFixture.ScratchRoot();
        using var second = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(first.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt")]);
        PreviewPayloadFixture.CreatePayload(second.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt")]);
        var firstPackage = Path.Combine(first.Root, "package");
        var secondPackage = Path.Combine(second.Root, "package");

        var firstResult = ConvertPayload(first.Root, firstPackage, terrainOverlayRules: null);
        var secondResult = ConvertPayload(second.Root, secondPackage, terrainOverlayRules: null);

        Assert.True(firstResult.Success, Joined(firstResult));
        Assert.True(secondResult.Success, Joined(secondResult));
        Assert.Null(firstResult.Model!.TerrainOverlays);
        Assert.Equal(MapPackageFormat.BaselineMaskPackageVersion, ManifestPackageVersion(firstPackage));
        Assert.False(ManifestHasMember(firstPackage, "terrainOverlays"));
        Assert.DoesNotContain(firstResult.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlaysEmitted);
        Assert.Equal(PackageDigests(firstPackage), PackageDigests(secondPackage));
    }

    [Fact]
    public void WithRules_EmitsOverlaysSortedWithClosedRingsRemovedAndHolesPreserved()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features:
        [
            Overlay("lot-b", Square(400, 100, 500, 200), "rock"),
            // Clockwise input: the converter must store the outer ring counter-clockwise.
            Overlay("lot-a", new GeoPolygon(Ring((100, 100), (100, 200), (200, 200), (200, 100))), "dirt"),
            Overlay("lot-c", new GeoPolygon(Ring((300, 300), (500, 300), (500, 500), (300, 500)), [Ring((350, 350), (350, 450), (450, 450), (450, 350))]), "dirt"),
        ]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        var overlays = result.Model!.TerrainOverlays!.Overlays;
        Assert.Equal(new[] { "lot-a", "lot-b", "lot-c" }, overlays.Select(overlay => overlay.Id).ToArray());
        Assert.Equal(new[] { "dirt", "rock", "dirt" }, overlays.Select(overlay => overlay.Material).ToArray());
        Assert.All(overlays, overlay => Assert.Equal(SourceId, overlay.SourceId));

        var lotA = overlays[0];
        Assert.Equal(4, lotA.OuterRing.Count);
        Assert.Null(lotA.InnerRings);
        Assert.Equal(
            Points((100, 100), (200, 100), (200, 200), (100, 200)),
            Points(lotA.OuterRing.Select(point => (point.X, point.Y))));
        Assert.True(SignedArea(lotA.OuterRing) > 0);

        var lotC = overlays[2];
        Assert.Equal(4, lotC.OuterRing.Count);
        Assert.True(SignedArea(lotC.OuterRing) > 0);
        var hole = Assert.Single(lotC.InnerRings!);
        Assert.Equal(4, hole.Count);
        Assert.True(SignedArea(hole) < 0);

        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlaysEmitted
            && notice.Message.Contains("(dirt 2, rock 1)", StringComparison.Ordinal));
        Assert.Equal(MapPackageFormat.BaselineMaskPackageVersion, ManifestPackageVersion(package));

        var reloaded = new PackageReader(package).Read().TerrainOverlays!.Overlays;
        Assert.Equal(overlays.Select(Describe), reloaded.Select(Describe));
    }

    [Fact]
    public void WithRules_AreByteIdenticalAcrossIndependentRuns()
    {
        using var first = new PreviewPayloadFixture.ScratchRoot();
        using var second = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(first.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt")]);
        PreviewPayloadFixture.CreatePayload(second.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt")]);

        var firstResult = ConvertPayload(first.Root, Path.Combine(first.Root, "package"), Rules);
        var secondResult = ConvertPayload(second.Root, Path.Combine(second.Root, "package"), Rules);

        Assert.True(firstResult.Success, Joined(firstResult));
        Assert.True(secondResult.Success, Joined(secondResult));
        Assert.Equal(PackageDigests(Path.Combine(first.Root, "package")), PackageDigests(Path.Combine(second.Root, "package")));
    }

    [Fact]
    public void UnselectedSource_IsNotPlanned()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt", sourceId: "other-source")]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        Assert.Null(result.Model!.TerrainOverlays);
        Assert.False(ManifestHasMember(package, "terrainOverlays"));
    }

    [Fact]
    public void MissingMaterialAttribute_FailsWithoutPackage()
    {
        AssertFailsWithoutPackage(Overlay("lot-x", Square(100, 100, 200, 200), material: null), GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid, "has no attribute 'material'");
    }

    [Fact]
    public void MaterialOutsidePalette_FailsWithoutPackage()
    {
        AssertFailsWithoutPackage(Overlay("lot-x", Square(100, 100, 200, 200), "sand"), GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid, "material 'sand'");
    }

    [Fact]
    public void BowTiePolygon_FailsWithoutPackage()
    {
        // The payload writer refuses self-intersecting polygons at commit, so the feature is injected
        // over a valid payload, as the water tests do, to reach the converter.
        var bowTie = new GeoPolygon(Ring((100, 100), (200, 200), (200, 100), (100, 200)));
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root);
        using var inner = PreviewPayloadFixture.OpenPayload(scratch.Root);
        using var reader = new FeatureOverrideReader(inner, [Overlay("lot-bow", bowTie)]);
        var package = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(
            reader, MapName, package, PreviewPayloadFixture.DefaultTextureMap(), terrainOverlayRules: Rules);

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.StartsWith(GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid + ": ", StringComparison.Ordinal)
            && diagnostic.Contains("invalid geometry", StringComparison.Ordinal));
        Assert.False(Directory.Exists(package));
    }

    [Fact]
    public void NonFiniteCoordinate_FailsTryPlanWithoutOverlays()
    {
        var feature = Overlay("lot-nan", new GeoPolygon(Ring((100, 100), (double.NaN, 100), (200, 200), (100, 200))));
        var overlays = new List<TerrainOverlay>();
        var notices = new List<GeneratedMapPackageNotice>();

        var planned = GeneratedTerrainOverlayBuilder.TryPlan(
            [feature], Grid(), PreviewPayloadFixture.PaletteNames, PreviewPayloadFixture.DefaultTextureMap(), Rules, overlays, notices);

        Assert.False(planned);
        Assert.Empty(overlays);
        Assert.Contains(notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid && notice.Message.Contains("non-finite", StringComparison.Ordinal));
    }

    [Fact]
    public void EmittedOverlays_CarryTheCanonicalTextureOfTheirMaterial()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-a", Square(100, 100, 200, 200), "dirt")]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules, ConcreteDirtTextureMap());

        Assert.True(result.Success, Joined(result));
        var overlay = Assert.Single(result.Model!.TerrainOverlays!.Overlays);
        Assert.Equal("dirt", overlay.Material);
        Assert.Equal("ConcreteType3", overlay.Texture);
        Assert.Contains("\"texture\": \"ConcreteType3\"", File.ReadAllText(Path.Combine(package, "manifest.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void MaterialWithoutCanonicalTexture_FailsTryPlanWithoutOverlays()
    {
        // A map that binds only grass and dirt leaves rock unresolvable, so rock overlays fail the plan.
        var textureMap = PreviewTextureMap.FromJson(
            """{ "grass": "GrassType1", "dirt": "DirtMediumType1" }""",
            new PreviewPayloadFixture.FakeCatalog(),
            new GeoDiagnosticBag());
        var feature = Overlay("lot-rock", Square(100, 100, 200, 200), "rock");
        var overlays = new List<TerrainOverlay>();
        var notices = new List<GeneratedMapPackageNotice>();

        var planned = GeneratedTerrainOverlayBuilder.TryPlan(
            [feature], Grid(), PreviewPayloadFixture.PaletteNames, textureMap!, Rules, overlays, notices);

        Assert.False(planned);
        Assert.Empty(overlays);
        Assert.Contains(notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid
            && notice.Message.Contains("material 'rock'", StringComparison.Ordinal)
            && notice.Message.Contains("texture", StringComparison.Ordinal));
    }

    [Fact]
    public void LineFeatureInSelectedSource_IsSkippedAndPackageIsWritten()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var line = new GeneratedFeature(
            GeneratedFeatureKind.Annotation,
            new GeoLineString([new GeoPosition(new Vector2d(100d, 100d)), new GeoPosition(new Vector2d(300d, 100d))]),
            SourceId,
            "line-1",
            "line-1#0",
            -1,
            new Dictionary<string, string> { [AttributeName] = "dirt" });
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-a", Square(400, 400, 500, 500), "dirt"), line]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        Assert.Single(result.Model!.TerrainOverlays!.Overlays);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlayFeaturesSkipped
            && notice.Message.Contains("line-1/line-1#0", StringComparison.Ordinal)
            && notice.Message.Contains("GeoLineString", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(package, "manifest.json")));
    }

    [Fact]
    public void PolygonEntirelyOutsidePlayableArea_IsSkippedAndPackageIsWritten()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-far", Square(3000, 3000, 3100, 3100), "dirt")]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        Assert.Null(result.Model!.TerrainOverlays);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.TerrainOverlayFeaturesSkipped
            && notice.Message.Contains("lot-far/lot-far#0", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(package, "manifest.json")));
    }

    [Fact]
    public void PolygonPartlyOutsidePlayableArea_IsClippedToTheInsidePiece()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-edge", Square(2500, 100, 2700, 200), "rock")]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        var overlay = Assert.Single(result.Model!.TerrainOverlays!.Overlays);
        Assert.Equal("lot-edge", overlay.Id);
        Assert.Equal(
            Points((2500, 100), (2560, 100), (2560, 200), (2500, 200)),
            Points(overlay.OuterRing.Select(point => (point.X, point.Y))));
    }

    [Fact]
    public void ConcavePolygonCrossingTheEdgeTwice_ClipsToSeveralPiecesWithSuffixedIds()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        // A C-shape open to the west: its two arms are separate inside the playable area and
        // join only beyond its east edge at x = 2560.
        var cShape = new GeoPolygon(Ring(
            (2400, 100), (2700, 100), (2700, 400), (2400, 400), (2400, 300), (2600, 300), (2600, 200), (2400, 200)));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Overlay("lot-c", cShape, "dirt")]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.True(result.Success, Joined(result));
        var overlays = result.Model!.TerrainOverlays!.Overlays;
        Assert.Equal(new[] { "lot-c", "lot-c_2" }, overlays.Select(overlay => overlay.Id).ToArray());
        Assert.All(overlays, overlay => Assert.Equal("dirt", overlay.Material));
        Assert.Equal(new[] { 100d, 300d }, overlays.Select(overlay => overlay.OuterRing.Min(point => point.Y)).Order());
        Assert.All(overlays, overlay => Assert.Equal(2560d, overlay.OuterRing.Max(point => point.X)));
    }

    private static PayloadGridDefinition Grid() =>
        new(2, 2, PreviewPayloadFixture.Transform(), PreviewPayloadFixture.PlayableArea(2, 2), null, new SlopeThresholds(45d, 15d));

    private static void AssertFailsWithoutPackage(GeneratedFeature feature, string code, string fragment)
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [feature]);
        var package = Path.Combine(scratch.Root, "package");

        var result = ConvertPayload(scratch.Root, package, Rules);

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.StartsWith(code + ": ", StringComparison.Ordinal) && diagnostic.Contains(fragment, StringComparison.Ordinal));
        Assert.False(Directory.Exists(package));
    }

    private static GeneratedMapPackageResult ConvertPayload(
        string payloadRoot,
        string package,
        IReadOnlyList<TerrainOverlayRule>? terrainOverlayRules,
        PreviewTextureMap? textureMap = null)
    {
        using var reader = PreviewPayloadFixture.OpenPayload(payloadRoot);

        return GeneratedMapPackageConverter.Convert(
            reader,
            MapName,
            package,
            textureMap ?? PreviewPayloadFixture.DefaultTextureMap(),
            terrainOverlayRules: terrainOverlayRules);
    }

    /// <summary>Binds dirt to a catalog block whose canonical name differs from the default binding.</summary>
    private static PreviewTextureMap ConcreteDirtTextureMap()
    {
        var textureMap = PreviewTextureMap.FromJson(
            """{ "grass": "GrassType1", "dirt": "ConcreteType3", "rock": "RockType1" }""",
            new ConcreteCatalog(),
            new GeoDiagnosticBag());

        return textureMap!;
    }

    private sealed class ConcreteCatalog : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames { get; } = ["GrassType1", "ConcreteType3", "RockType1"];
    }

    private static GeneratedFeature Overlay(string featureId, GeoGeometry geometry, string? material = "dirt", string sourceId = SourceId)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (material is not null)
        {
            attributes[AttributeName] = material;
        }

        return new GeneratedFeature(GeneratedFeatureKind.Annotation, geometry, sourceId, featureId, featureId + "#0", -1, attributes);
    }

    private static GeoPosition Position(double x, double y) => new(new Vector2d(x, y));

    private static GeoRing Ring(params (double X, double Y)[] points)
    {
        var ring = points.Select(point => Position(point.X, point.Y)).ToList();
        ring.Add(ring[0]);

        return new GeoRing(ring);
    }

    private static GeoPolygon Square(double left, double bottom, double right, double top) =>
        new(Ring((left, bottom), (right, bottom), (right, top), (left, top)));

    private static string Joined(GeneratedMapPackageResult result) => string.Join("; ", result.Diagnostics);

    private static IReadOnlyList<string> Points(params (double X, double Y)[] points) => Points(points.AsEnumerable());

    private static IReadOnlyList<string> Points(IEnumerable<(double X, double Y)> points) =>
        points
            .Select(point => point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture))
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string Describe(TerrainOverlay overlay)
    {
        var holes = (overlay.InnerRings ?? []).Select(ring => string.Join(";", ring.Select(point => point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture))));

        return string.Join("|", overlay.Id, overlay.SourceId, overlay.Material,
            string.Join(";", overlay.OuterRing.Select(point => point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture))),
            string.Join("/", holes));
    }

    private static double SignedArea(IReadOnlyList<TerrainOverlayPosition> ring)
    {
        var area = 0d;
        for (var index = 0; index < ring.Count; index++)
        {
            var current = ring[index];
            var next = ring[(index + 1) % ring.Count];
            area += (current.X * next.Y) - (next.X * current.Y);
        }

        return area / 2d;
    }

    private static int ManifestPackageVersion(string package)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "manifest.json")));

        return document.RootElement.GetProperty("packageVersion").GetInt32();
    }

    private static bool ManifestHasMember(string package, string member)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "manifest.json")));

        return document.RootElement.TryGetProperty(member, out _);
    }

    private static string[] PackageDigests(string target) =>
        Directory.GetFiles(target, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(target, path) + ":" + System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
            .ToArray();

    private sealed class FeatureOverrideReader : IGeneratedMapPayloadReader
    {
        private readonly IGeneratedMapPayloadReader _inner;

        public FeatureOverrideReader(IGeneratedMapPayloadReader inner, IReadOnlyList<GeneratedFeature> features)
        {
            _inner = inner;
            var metadata = inner.Metadata;
            Metadata = new GeneratedMapPayloadMetadata(
                metadata.Grid, metadata.Palette, features, metadata.ManifestSha256Hex, metadata.Provenance, metadata.Chunks);
        }

        public GeneratedMapPayloadMetadata Metadata { get; }

        public GeneratedMapPayloadReport Report => _inner.Report;

        public TerrainChunk? ReadTerrain(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadTerrain(chunkX, chunkY, diagnostics, cancellationToken);

        public MaterialChunk? ReadMaterial(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadMaterial(chunkX, chunkY, diagnostics, cancellationToken);

        public TerrainMaskChunk? ReadMask(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadMask(chunkX, chunkY, diagnostics, cancellationToken);

        public ImageryChunk? ReadImagery(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadImagery(chunkX, chunkY, diagnostics, cancellationToken);

        public bool TrySampleHeight(double gameX, double gameY, out double gameZ, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.TrySampleHeight(gameX, gameY, out gameZ, diagnostics, cancellationToken);

        public bool TrySampleImagery(double gameX, double gameY, out RgbaValue value, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.TrySampleImagery(gameX, gameY, out value, diagnostics, cancellationToken);

        public void Dispose()
        {
        }
    }
}
