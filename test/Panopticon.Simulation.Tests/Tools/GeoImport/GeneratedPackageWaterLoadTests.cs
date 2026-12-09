#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Sampling;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Panopticon.Utilities;
using Xunit;
using MapPolygonTriggerRecord = Panopticon.Content.Importing.Maps.MapPolygonTriggerRecord;
using MapPolygonTriggersRecord = Panopticon.Content.Importing.Maps.MapPolygonTriggersRecord;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class GeneratedPackageWaterLoadTests
{
    // Fixture distances are authored in legacy units; S converts them to runtime meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    [GameFact(SageGame.CncGenerals)]
    public void SelectedHydroPayload_LoadsRendersAndChangesOnlyWaterMembersAndHeights()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "r5-g6-water", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var payload = StagePayload(Path.Combine(root, "payload"));
            var off = Path.Combine(root, "off");
            var on = Path.Combine(root, "on");
            Convert(payload, off, false);
            Convert(payload, on, true);

            var offFiles = PackageFiles(off);
            var onFiles = PackageFiles(on);
            foreach (var file in offFiles.Keys.Union(onFiles.Keys))
            {
                if (IsWaterMember(file))
                {
                    continue;
                }

                Assert.True(offFiles.ContainsKey(file) && onFiles.ContainsKey(file), $"Unexpected package member delta: {file}");
                Assert.Equal(offFiles[file], onFiles[file]);
            }

            Assert.NotEqual(offFiles["manifest.json"], onFiles["manifest.json"]);
            Assert.False(offFiles.ContainsKey("retained/PolygonTriggers.bin"));
            Assert.True(onFiles.ContainsKey("retained/PolygonTriggers.bin"));

            using var game = NewGame(Path.Combine(root, "user"));
            game.LoadMap(off, [], GameType.SinglePlayer);
            game.Panel.EnsureFrame(new Rectangle(0, 0, 640, 480));
            game.Render();
            Assert.Equal(0, game.Graphics.RenderPipeline!.Statistics.ItemsWater);

            var renderItems = LoadWaterItems(game, on);
            Assert.Equal(1, game.Graphics.RenderPipeline!.Statistics.ItemsWater);
            Assert.Single(renderItems);
            Assert.Equal((float)UnitConversionPolicy.ScaleLength(8d), renderItems[0].World.Translation.Y);

            // The layout origin moves down by the 20 game unit shift so the world plane stays at -12.
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(on, "manifest.json")));
            var origin = manifest.RootElement
                .GetProperty("layout")
                .GetProperty("geospatialTransform")
                .GetProperty("verticalOrigin")
                .GetProperty("value")
                .GetDouble();
            Assert.True(Math.Abs(origin - -20d) <= 1e-9, $"Vertical origin was {origin}.");
            Assert.True(Math.Abs(origin + 8d - -12d) <= 1e-9, $"Origin {origin} plus stored z 8 does not reach -12.");

            var resident = MapPackageConverter.ToMapFile(new PackageReader(on).Read());
            var trigger = Assert.Single(resident.PolygonTriggers!.Triggers);
            var outline = trigger.Points.Select(point => new Vector2(point.X, point.Y)).ToArray();
            Triangulator.Triangulate(outline, WindingOrder.CounterClockwise, out var vertices, out var indices);
            var area = 0d;
            for (var i = 0; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i + 1]];
                var c = vertices[indices[i + 2]];
                area += Math.Abs(((double)(b.X - a.X) * (c.Y - a.Y)) - ((double)(b.Y - a.Y) * (c.X - a.X))) / 2d;
                var center = (a + b + c) / 3f;
                Assert.False(center.X > 40 * S && center.X < 60 * S && center.Y > 40 * S && center.Y < 60 * S);
            }

            Assert.Equal(UnitConversionPolicy.ScaleArea(6000d), area, UnitConversionPolicy.ScaleArea(6000d) * 1e-6d);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void DirectlyAuthoredNegativeWaterTrigger_LoadsAtSignedHeight()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "r5-g6-water", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var payload = StagePayload(Path.Combine(root, "payload"));
            var on = Path.Combine(root, "on");
            Convert(payload, on, true);

            // The converter output keeps the trigger as a retained section; the authored record is
            // rebuilt from the loaded trigger with the converter's field defaults and signed Z.
            var interchange = new PackageReader(on).Read();
            var loaded = Assert.Single(MapPackageConverter.ToMapFile(interchange).PolygonTriggers!.Triggers);
            var signed = new MapPolygonTriggerRecord(
                loaded.Name, loaded.LayerName, loaded.TriggerId, loaded.IsWater, loaded.IsRiver, loaded.RiverStart,
                loaded.Points.Select(point => new Vector3(
                    (float)Math.Round(UnitConversionPolicy.UnscaleLength(point.X)),
                    (float)Math.Round(UnitConversionPolicy.UnscaleLength(point.Y)),
                    -12f)).ToArray(),
                false, Vector2.Zero, null, null, null, null, null, null, 0, 0, 0, 0, 0);
            var retained = interchange.RetainedSections
                .Where(section => section.SectionName != Panopticon.Data.Map.PolygonTriggers.AssetName)
                .ToArray();
            var authored = interchange with
            {
                RetainedSections = retained,
                PolygonTriggers = new MapPolygonTriggersRecord(4, [signed]),
            };

            var authoredRoot = Path.Combine(root, "authored");
            var write = LegacyMapPackageImporter.Write(authored, authoredRoot);
            Assert.True(write.Success, string.Join("; ", write.Diagnostics));

            using var game = NewGame(Path.Combine(root, "user"));
            var renderItems = LoadWaterItems(game, authoredRoot);
            Assert.Equal(1, game.Graphics.RenderPipeline!.Statistics.ItemsWater);
            Assert.Single(renderItems);
            Assert.Equal((float)UnitConversionPolicy.ScaleLength(-12d), renderItems[0].World.Translation.Y);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static List<Panopticon.Graphics.Rendering.RenderItem> LoadWaterItems(Game game, string map)
    {
        game.LoadMap(map, [], GameType.SinglePlayer);
        var renderItems = new List<Panopticon.Graphics.Rendering.RenderItem>();
        var pipeline = game.Graphics.RenderPipeline!;
        void OnBuild(object? _, Panopticon.Graphics.Rendering.BuildingRenderListEventArgs args)
        {
            var items = args.RenderList.Water.RenderItems;
            for (var i = 0; i < items.Length; i++)
            {
                renderItems.Add(items[i]);
            }
        }

        pipeline.BuildingRenderList += OnBuild;
        try
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, 640, 480));
            game.Render();
        }
        finally
        {
            pipeline.BuildingRenderList -= OnBuild;
        }

        return renderItems;
    }

    private static bool IsWaterMember(string file) =>
        file is "manifest.json" or "retained/PolygonTriggers.bin" || (file.StartsWith("layers/heights_", StringComparison.Ordinal) && file.EndsWith(".bin", StringComparison.Ordinal));

    private static string StagePayload(string path)
    {
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(path, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);
        var palette = new MaterialPalette(["grass", "dirt"]);
        var terrain = writer.WriteTerrain(new TerrainChunk(0, 0, new float[ChunkLayout.StoredPointsPerChunkAxis * ChunkLayout.StoredPointsPerChunkAxis]));
        var materials = writer.WriteMaterial(new MaterialChunk(0, 0, palette, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
        var masks = writer.WriteMask(new TerrainMaskChunk(0, 0, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
        var feature = new GeneratedFeature(GeneratedFeatureKind.Water,
            new GeoPolygon(new GeoRing([P(10, 10), P(90, 10), P(90, 90), P(10, 90), P(10, 10)]),
                [new GeoRing([P(40, 40), P(60, 40), P(60, 60), P(40, 60), P(40, 40)])]),
            "hydro-a", "reach-1", "hydro-a/reach-1#0", -1,
            new Dictionary<string, string>
            {
                ["waterLevelMeters"] = "-12",
                ["waterLevelDatum"] = "EGM96",
                ["waterLevelUncertaintyMeters"] = "0.2",
                ["waterLevelMethod"] = "survey",
                ["waterLevelEvidence"] = "synthetic-test",
                ["waterDepthMeters"] = "6.6",
                ["waterDepthSource"] = "synthetic-test",
            });
        var transform = new GeospatialMapTransform([CoordinateSystemId.Wgs84], CoordinateSystemId.Utm(31, true),
            new Vector2d(500000, 6000000), 1, "EGM96", 0, 1);
        var grid = new PayloadGridDefinition(1, 1, transform,
            new GeoPolygon(new GeoRing([P(500000, 6000000), P(506280, 6000000), P(506280, 6006280), P(500000, 6006280), P(500000, 6000000)])),
            null, new SlopeThresholds(45, 15));
        var metadata = new GeneratedMapPayloadMetadata(grid, palette, [feature], new string('7', 64), [],
            [new PayloadChunkDescriptor(0, 0, terrain!, materials!, masks!, null)]);
        var sha = writer.WriteMetadata(metadata);
        Assert.NotNull(sha);
        Assert.True(writer.WriteReport(new GeneratedMapPayloadReport([], new PayloadTerrainGenerationSummary(
            SamplingSummary(), 0, 0, 0),
            new PayloadMaskGenerationSummary(45, 15, 1, 4, 0, 0, 0, 0, 0, 0, 0, 0),
            new PayloadFeatureGenerationSummary(1,
                Enum.GetValues<GeneratedFeatureKind>().Select(kind =>
                    new PayloadFeatureKindCount(kind, kind == GeneratedFeatureKind.Water ? 1 : 0)).ToArray()),
            [new PayloadValidationCheck("payload", "chunk-inventory", PayloadValidationStatus.Passed, message: "Inventory complete.")], sha!)));
        Assert.True(writer.TryCommit());
        return path;
    }

    private static GeoPosition P(double x, double y) => new(new Vector2d(x, y));

    private static PayloadSamplingSummary SamplingSummary() =>
        new(0, 0, 0, 0,
            Enum.GetValues<SampleKernel>().Select(kernel => new PayloadKernelSampleCount(kernel, 0)).ToArray(),
            new PayloadObservedRanges(
                gsdRatioX: new PayloadObservedRange(0.98, 1.02),
                gsdRatioY: new PayloadObservedRange(0.97, 1.03)));

    private static void Convert(string payload, string output, bool select)
    {
        var args = new List<string> { "package", "--payload", payload, "--out", output, "--name", "water" };
        if (select)
        {
            args.AddRange(["--water-source", "hydro-a"]);
        }

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var result = GeoImportCli.Run(args.ToArray(), stdout, stderr, CancellationToken.None);
        Assert.True(result == 0, stderr.ToString());
    }

    private static SortedDictionary<string, byte[]> PackageFiles(string root) =>
        new(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllBytes), StringComparer.Ordinal);

    private static Game NewGame(string userRoot)
    {
        Directory.CreateDirectory(userRoot);
        return new Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot }, window: null);
    }
}
