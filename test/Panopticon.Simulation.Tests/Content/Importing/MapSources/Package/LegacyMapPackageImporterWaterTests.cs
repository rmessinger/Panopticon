#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources.Package;

public sealed class LegacyMapPackageImporterWaterTests
{
    [Fact]
    public void TypedPolygonTriggers_AreRetainedAndRestoreSignedWaterElevation()
    {
        var map = MapFile.CreateFromHeights(new ushort[2, 2], 0, GeneralsMapDefaults.DefaultTextureName, GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames);
        var interchange = new LegacyMapReader(map).Read() with
        {
            PolygonTriggers = new MapPolygonTriggersRecord(4,
            [
                new MapPolygonTriggerRecord(
                    "NativeWater", null, 7, true, false, 0,
                    [new Vector3(1, 2, -37), new Vector3(8, 2, -37), new Vector3(8, 9, -37), new Vector3(1, 9, -37)],
                    false, Vector2.Zero, null, null, null, null, null, null, 0, 0, 0, 0, 0)
            ])
        };
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        try
        {
            var write = LegacyMapPackageImporter.Write(interchange, root);
            Assert.True(write.Success, string.Join("; ", write.Diagnostics));
            Assert.True(File.Exists(Path.Combine(root, "retained", "PolygonTriggers.bin")));
            Assert.Contains("PolygonTriggers", File.ReadAllText(Path.Combine(root, "manifest.json")));

            var roundTripped = new PackageReader(root).Read();
            var mapFile = MapFile.FromInterchange(roundTripped);
            Assert.Equal((ushort)4, mapFile.PolygonTriggers!.Version);
            var trigger = Assert.Single(mapFile.PolygonTriggers.Triggers);
            Assert.True(trigger.IsWater);
            Assert.Equal(4, trigger.Points.Length);
            Assert.All(trigger.Points, point => Assert.Equal((float)UnitConversionPolicy.ScaleLength(-37), point.Z));

            var secondRoot = Path.Combine(root, "second");
            Assert.True(LegacyMapPackageImporter.Write(roundTripped, secondRoot).Success);
            Assert.True(File.Exists(Path.Combine(secondRoot, "retained", "PolygonTriggers.bin")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
