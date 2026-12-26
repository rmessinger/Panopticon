using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Mods.Generals;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Utilities;
using Xunit;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

public sealed class GeneratedPackageWaterRetentionTests
{
    // Metric cutover scale: fixture distances are authored in legacy game units; runtime values are meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    [Fact]
    public void OrdinaryOpenResaveAndSaveAsRetainNativeWaterBytesAndHoleGeometry()
    {
        var root = Path.Combine(Path.GetTempPath(), "generated-water-retention-" + Guid.NewGuid().ToString("N"));
        var original = Path.Combine(root, "original");
        var copied = Path.Combine(root, "copied");
        Directory.CreateDirectory(root);

        try
        {
            var mapFile = MapFile.CreateFromHeights(new ushort[2, 2], 0, GeneralsMapDefaults.DefaultTextureName, GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames);
            var outer = new[]
            {
                new Vector2(10, 10), new Vector2(90, 10), new Vector2(90, 30),
                new Vector2(30, 30), new Vector2(30, 90), new Vector2(10, 90),
            };
            var hole = new[]
            {
                new Vector2(15, 15), new Vector2(25, 15), new Vector2(25, 25), new Vector2(15, 25),
            };
            var outline = Triangulator.CutHoleInShape(outer, hole);
            var interchange = new LegacyMapReader(mapFile).Read() with
            {
                PolygonTriggers = new MapPolygonTriggersRecord(4,
                [
                    new MapPolygonTriggerRecord(
                        "NativeWater", null, 27, true, false, 0,
                        outline.Select(point => new Vector3(point.X, point.Y, -37)).ToArray(),
                        false, Vector2.Zero, null, null, null, null, null, null, 0, 0, 0, 0, 0)
                ])
            };
            var write = LegacyMapPackageImporter.Write(interchange, original);
            Assert.True(write.Success, string.Join("; ", write.Diagnostics));

            var expectedFile = Path.Combine(original, "retained", "PolygonTriggers.bin");
            var expectedHash = Hash(expectedFile);
            var opened = EditorMap.OpenPackage(original);
            AssertWater(opened.MapFile.PolygonTriggers);
            opened.Save();
            Assert.Equal(expectedHash, Hash(expectedFile));
            AssertWater(EditorMap.OpenPackage(original).MapFile.PolygonTriggers);
            Assert.Equal(expectedHash, Hash(expectedFile));

            var saveAsDocument = EditorMap.OpenPackage(original);
            saveAsDocument.SaveAsPackage(copied);
            var copiedFile = Path.Combine(copied, "retained", "PolygonTriggers.bin");
            Assert.Equal(expectedHash, Hash(copiedFile));
            var reloaded = EditorMap.OpenPackage(copied);
            AssertWater(reloaded.MapFile.PolygonTriggers);
            Assert.Equal(expectedHash, Hash(copiedFile));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void AssertWater(PolygonTriggers? triggers)
    {
        Assert.NotNull(triggers);
        Assert.Equal((ushort)4, triggers.Version);
        var trigger = Assert.Single(triggers.Triggers);
        Assert.Equal(27u, trigger.TriggerId);
        Assert.True(trigger.IsWater);
        Assert.False(trigger.IsRiver);
        Assert.Equal(12, trigger.Points.Length);
        Assert.All(trigger.Points, point => Assert.Equal((float)UnitConversionPolicy.ScaleLength(-37), point.Z));

        var outline = trigger.Points.Select(point => new Vector2(point.X, point.Y)).ToArray();
        Triangulator.Triangulate(outline, WindingOrder.CounterClockwise, out var vertices, out var indices);
        var area = 0d;
        for (var index = 0; index < indices.Length; index += 3)
        {
            var a = vertices[indices[index]];
            var b = vertices[indices[index + 1]];
            var c = vertices[indices[index + 2]];
            area += Math.Abs(((double)(b.X - a.X) * (c.Y - a.Y)) - ((double)(b.Y - a.Y) * (c.X - a.X))) / 2d;
            var centroid = (a + b + c) / 3f;
            Assert.False(centroid.X > 14 * S && centroid.X < 26 * S && centroid.Y > 14 * S && centroid.Y < 26 * S);
        }

        var expectedArea = UnitConversionPolicy.ScaleArea(2700d);
        Assert.True(Math.Abs(area - expectedArea) <= expectedArea * 1e-6, $"triangulated area {area}, expected {expectedArea}.");
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
