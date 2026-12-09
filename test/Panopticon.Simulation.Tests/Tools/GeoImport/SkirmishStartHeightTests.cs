using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Preview;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Scripting;
using Panopticon.Terrain;
using Panopticon.Tests.Benchmarks;
using Panopticon.Tests.Data;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Slot-generated <c>Player_N_Start</c> waypoints are terrain-relative (Z zero): the engine adds the terrain height
/// once when it seats the starting building, and the starting unit inherits that building Z. Install-free facts run the
/// converter, save, and reopen; the installed facts boot the reopened package and measure the scene straight after
/// <c>StartRun</c>, before any update.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SkirmishStartHeightTests(ITestOutputHelper output)
{
    // Metric cutover scale: fixture distances are authored in legacy game units; runtime values are meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const string UsaFaction = "FactionAmerica";

    private const string GlaFaction = "FactionGLA";

    private const string UsaSide = "USA";

    private const string GlaSide = "GLA";

    private const string PlayerOneStart = "Player_1_Start";

    private const string PlayerTwoStart = "Player_2_Start";

    private const string EditorWaypointName = "Editor_Wp";

    private const int EditorWaypointId = 9;

    private const double EditorWaypointX = 2200d;

    private const double EditorWaypointY = 400d;

    private const double EditorWaypointZ = 7d;

    private const double AuthoredOffset = 2.5d;

    private const double DeclaredUsaX = 100d;

    private const double DeclaredUsaY = 100d;

    private const double DeclaredGlaX = 300d;

    private const double DeclaredGlaY = 300d;

    private const double ToleranceGameUnits = 0.001d;

    private const double DistinctHeightGameUnits = 0.5d;

    private const string MapNameA = "SkirmishStartHeightA";

    private const string MapNameB = "SkirmishStartHeightB";

    private const string MapNameC = "SkirmishStartHeightC";

    private const string MapNameD = "SkirmishStartHeightD";

    private const string SlotManifestName = "manifest-skirmish-slots.json";

    private static readonly ColorRgb[] SlotColours = [new ColorRgb(255, 0, 0), new ColorRgb(0, 255, 0)];

    private static readonly string[] MappedWaypointNames = ["Player_1_Start", "Player_2_Start", "farpoint", "ridgepeak"];

    [Fact]
    public void SlotStarts_CarryZeroOffset_OnNonzeroUnevenTerrain_AndOutputIsDeterministic()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = NewScratch();

        try
        {
            var manifest = WriteManifestWithoutAuthoredStarts(project.ManifestPath);
            var first = ImportAndSave(project, manifest, DeclaredSlots(), Path.Combine(scratch, "first"), MapNameA);
            var reopened = EditorMap.OpenPackage(first);
            var heightMap = new HeightMap(reopened.MapFile.HeightMapData);

            var usaStart = PackageWaypoint(first, PlayerOneStart);
            var glaStart = PackageWaypoint(first, PlayerTwoStart);
            var usaTerrain = heightMap.GetHeight((float)(DeclaredUsaX * S), (float)(DeclaredUsaY * S));
            var glaTerrain = heightMap.GetHeight((float)(DeclaredGlaX * S), (float)(DeclaredGlaY * S));
            output.WriteLine($"USA start Z {usaStart.Z}, terrain {usaTerrain}; GLA start Z {glaStart.Z}, terrain {glaTerrain}.");

            AssertNear(0d, usaStart.Z, $"{PlayerOneStart} Z must be terrain-relative zero");
            AssertNear(0d, glaStart.Z, $"{PlayerTwoStart} Z must be terrain-relative zero");
            Assert.True(Math.Abs(usaTerrain) > ToleranceGameUnits * S, "The USA start sits on zero terrain.");
            Assert.True(Math.Abs(glaTerrain) > ToleranceGameUnits * S, "The GLA start sits on zero terrain.");
            Assert.True(Math.Abs(usaTerrain - glaTerrain) > DistinctHeightGameUnits * S, "The two starts sit on terrain within 0.5 game units of each other.");

            var second = ImportAndSave(project, manifest, DeclaredSlots(), Path.Combine(scratch, "second"), MapNameA);
            Assert.Equal(usaStart, PackageWaypoint(second, PlayerOneStart));
            Assert.Equal(glaStart, PackageWaypoint(second, PlayerTwoStart));
        }
        finally
        {
            Cleanup(scratch);
        }
    }

    [Fact]
    public void UnconfiguredOutputHasNoSlotStarts_AndMappedWaypointsKeepTheirElevation()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = NewScratch();

        try
        {
            var package = ImportAndSave(project, project.ManifestPath, null, Path.Combine(scratch, "package"), MapNameB);
            var names = new PackageReader(package).Read().Waypoints!.Waypoints
                .Select(waypoint => waypoint.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(MappedWaypointNames.OrderBy(name => name, StringComparer.Ordinal), names);

            var mapHeights = EditorMap.OpenPackage(package).MapFile.HeightMapData;
            var heightMap = new HeightMap(mapHeights);

            // Mapped Z keeps the source float height, while the heightmap reads the 16-bit lattice in VerticalScale steps,
            // so the comparison tolerates half a step.
            var quantizationTolerance = mapHeights.VerticalScale / 2d;

            foreach (var name in new[] { "ridgepeak", "farpoint", PlayerOneStart })
            {
                var waypoint = PackageWaypoint(package, name);
                var terrain = heightMap.GetHeight((float)UnitConversionPolicy.ScaleLength(waypoint.X), (float)UnitConversionPolicy.ScaleLength(waypoint.Y));
                output.WriteLine($"{name}: X {waypoint.X}, Y {waypoint.Y}, Z {waypoint.Z}, terrain {terrain}.");

                Assert.True(Math.Abs(waypoint.Z) > ToleranceGameUnits, $"{name} is zero; mapped elevation was dropped.");
                Assert.True(
                    Math.Abs(terrain - (float)UnitConversionPolicy.ScaleLength(waypoint.Z)) <= quantizationTolerance,
                    $"{name} does not keep its absolute elevation: terrain {terrain}, Z {waypoint.Z}, tolerance {quantizationTolerance}.");
            }
        }
        finally
        {
            Cleanup(scratch);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void SlotStarts_BuildingsAndUnitsInheritStartTerrainOnce_BeforeAnyUpdate()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = NewScratch();

        try
        {
            var manifest = WriteManifestWithoutAuthoredStarts(project.ManifestPath);
            var package = ImportAndSave(project, manifest, DeclaredSlots(), Path.Combine(scratch, "package"), MapNameC);
            var measured = MeasureAfterStartRun(package, Path.Combine(scratch, "user"));

            Assert.Equal(0, measured.Frame);
            AssertInheritsStartTerrainOnce(measured.Usa);
            AssertInheritsStartTerrainOnce(measured.Gla);
            Assert.True(Math.Abs(measured.Usa.StartTerrain) > ToleranceGameUnits * S, "The USA start sits on zero terrain.");
            Assert.True(Math.Abs(measured.Gla.StartTerrain) > ToleranceGameUnits * S, "The GLA start sits on zero terrain.");
            Assert.True(Math.Abs(measured.Usa.StartTerrain - measured.Gla.StartTerrain) > DistinctHeightGameUnits * S, "The two starts sit on terrain within 0.5 game units of each other.");
        }
        finally
        {
            Cleanup(scratch);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void AuthoredStartOffset_IsAddedOnce_AndUnrelatedWaypointZIsUntouched()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = NewScratch();

        try
        {
            var manifest = WriteManifestWithoutAuthoredStarts(project.ManifestPath);
            var first = ImportAndSave(project, manifest, DeclaredSlots(), Path.Combine(scratch, "first"), MapNameD);

            var document = EditorMap.OpenPackage(first);
            var playerOne = document.MapFile.ObjectsList.Objects.Single(mapObject => IsWaypoint(mapObject, PlayerOneStart));
            playerOne.Position = new Vector3(playerOne.Position.X, playerOne.Position.Y, (float)UnitConversionPolicy.ScaleLength(AuthoredOffset));
            document.MapFile.ObjectsList.AddObject(Waypoint.CreateWaypointMapObject(
                new Vector3((float)(EditorWaypointX * S), (float)(EditorWaypointY * S), (float)(EditorWaypointZ * S)),
                EditorWaypointId,
                EditorWaypointName));

            var edited = Path.Combine(scratch, "edited");
            document.SaveAsPackage(edited);

            var measured = MeasureAfterStartRun(edited, Path.Combine(scratch, "user"));

            Assert.Equal(0, measured.Frame);
            AssertNear(measured.Usa.BuildingTerrain + (float)UnitConversionPolicy.ScaleLength(AuthoredOffset), measured.Usa.BuildingZ, "The USA building is not terrain plus the authored offset, once.");
            AssertNear(measured.Gla.BuildingTerrain, measured.Gla.BuildingZ, "The GLA building is not on terrain.");
            AssertNear(measured.Usa.BuildingZ, measured.Usa.UnitZ, "The USA starting unit does not inherit the building Z (terrain plus the authored offset, once).");
            AssertNear(measured.Gla.BuildingZ, measured.Gla.UnitZ, "The GLA starting unit does not inherit the building Z.");
            Assert.True(measured.EditorWaypointZ.HasValue, $"{EditorWaypointName} is absent from the scene.");
            AssertNear(EditorWaypointZ * S, measured.EditorWaypointZ!.Value, $"{EditorWaypointName} Z changed.");
        }
        finally
        {
            Cleanup(scratch);
        }
    }

    private static GeneratedMapSkirmishSlot[] DeclaredSlots()
    {
        return
        [
            new GeneratedMapSkirmishSlot(UsaFaction, DeclaredUsaX, DeclaredUsaY),
            new GeneratedMapSkirmishSlot(GlaFaction, DeclaredGlaX, DeclaredGlaY),
        ];
    }

    private static string ImportAndSave(
        B4bImportTestProject project,
        string manifestPath,
        GeneratedMapSkirmishSlot[]? slots,
        string packageRoot,
        string mapName)
    {
        var result = WorldBuilderGeospatialImporter.Run(
            new WorldBuilderGeospatialImportOptions(manifestPath, mapName, project.TextureMap, slots));

        if (!result.Success || result.Document is null)
        {
            throw new InvalidOperationException("The WorldBuilder import failed.");
        }

        result.Document.SaveAsPackage(packageRoot);
        return packageRoot;
    }

    private static (double X, double Y, double Z) PackageWaypoint(string packageRoot, string name)
    {
        var waypoints = new PackageReader(packageRoot).Read().Waypoints
            ?? throw new InvalidOperationException("The package has no waypoints.");
        var waypoint = waypoints.Waypoints.Single(candidate => candidate.Name == name);
        return (waypoint.X.Value, waypoint.Y.Value, waypoint.Z.Value);
    }

    /// <summary>
    /// Boots the package the way <c>SedanSkirmishPlayRuntime.Play</c> does, then reads the scene before any update.
    /// The reads run straight after <c>StartRun</c>; the caller asserts the frame recorded here.
    /// </summary>
    private StartRunMeasurement MeasureAfterStartRun(string packageDirectory, string userRoot)
    {
        Directory.CreateDirectory(userRoot);
        var playerSettings = new[]
        {
            new PlayerSetting(1, UsaFaction, SlotColours[0], 0, PlayerOwner.Player, UsaSide),
            new PlayerSetting(2, GlaFaction, SlotColours[1], 0, PlayerOwner.EasyAi, GlaSide),
        };

        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            window: null);

        game.StartSkirmishOrMultiPlayerGame(packageDirectory, new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();

        // Read straight after StartRun: no Update, render, or warm-up runs before these reads.
        var frame = (int)game.GameLogic.CurrentFrame.Value;
        var scene = game.Scene3D ?? throw new InvalidOperationException("The skirmish start produced no 3D scene.");
        var heightMap = scene.Terrain.HeightMap;

        SlotMeasurement Measure(int slot, string faction)
        {
            var owner = scene.Players.FirstOrDefault(player => player.Side == faction);
            var hasStart = scene.Waypoints.TryGetPlayerStart(slot, out var start) && start is not null;
            var startX = hasStart ? start!.Position.X : 0f;
            var startY = hasStart ? start!.Position.Y : 0f;
            var startZ = hasStart ? start!.Position.Z : 0f;

            var building = owner is null
                ? null
                : scene.GameObjects.Objects.FirstOrDefault(candidate => candidate.Owner == owner
                    && candidate.Definition.KindOf.Get(ObjectKinds.Structure));
            var unit = owner is null
                ? null
                : scene.GameObjects.Objects.FirstOrDefault(candidate => candidate.Owner == owner
                    && !candidate.Definition.KindOf.Get(ObjectKinds.Structure)
                    && candidate.AIUpdate is not null);

            var unitTerrain = unit is null ? 0d : heightMap.GetHeight(unit.Translation.X, unit.Translation.Y);
            var unitZ = unit is null ? 0d : unit.Translation.Z;

            // The unit's spawn placement is engine policy outside this fix; its clearance is reported, not asserted.
            var unitClearance = unit is null ? 0d : unitZ - unitTerrain;

            return new SlotMeasurement(
                faction,
                startZ,
                heightMap.GetHeight(startX, startY),
                building is not null,
                building is null ? 0d : building.Translation.Z,
                building is null ? 0d : heightMap.GetHeight(building.Translation.X, building.Translation.Y),
                unit is not null,
                unitZ,
                unitTerrain,
                unitClearance);
        }

        var usa = Measure(1, UsaFaction);
        var gla = Measure(2, GlaFaction);

        double? editorZ = null;

        if (scene.Waypoints.TryGetByName(EditorWaypointName, out var editor) && editor is not null)
        {
            editorZ = editor.Position.Z;
        }

        output.WriteLine($"frame {frame}; USA start Z {usa.StartZ}, start terrain {usa.StartTerrain}, building Z {usa.BuildingZ} (terrain {usa.BuildingTerrain}), unit Z {usa.UnitZ} (terrain {usa.UnitTerrain}).");
        output.WriteLine($"frame {frame}; GLA start Z {gla.StartZ}, start terrain {gla.StartTerrain}, building Z {gla.BuildingZ} (terrain {gla.BuildingTerrain}), unit Z {gla.UnitZ} (terrain {gla.UnitTerrain}).");
        output.WriteLine($"unit clearance at own XY (unit Z minus terrain, not asserted): USA {usa.UnitClearance}, GLA {gla.UnitClearance}.");
        output.WriteLine($"{EditorWaypointName} Z {editorZ?.ToString() ?? "absent"}.");

        return new StartRunMeasurement(frame, usa, gla, editorZ);
    }

    private static void AssertInheritsStartTerrainOnce(SlotMeasurement slot)
    {
        AssertNear(0d, slot.StartZ, $"{slot.Faction} start waypoint Z must be terrain-relative zero");
        Assert.True(slot.HasBuilding, $"{slot.Faction} has no starting building.");
        AssertNear(slot.StartTerrain, slot.BuildingZ, $"{slot.Faction} starting building is not on the start terrain once");
        Assert.True(slot.HasUnit, $"{slot.Faction} has no starting unit.");
        AssertNear(slot.BuildingZ, slot.UnitZ, $"{slot.Faction} starting unit does not inherit the building Z once");
    }

    private static void AssertNear(double expected, double actual, string message)
    {
        Assert.True(Math.Abs(expected - actual) <= ToleranceGameUnits * S, $"{message}: expected {expected}, actual {actual}.");
    }

    private static bool IsWaypoint(MapObject mapObject, string name)
    {
        return mapObject.TypeName == Waypoint.ObjectTypeName
            && mapObject.Properties.TryGetValue("waypointName", out var property)
            && property.Value is string value
            && value == name;
    }

    private static string WriteManifestWithoutAuthoredStarts(string manifestPath)
    {
        var manifest = JsonObject.Parse(File.ReadAllText(manifestPath))!;
        var featureMappings = (JsonArray)manifest["featureMappings"]!;

        for (var index = featureMappings.Count - 1; index >= 0; index--)
        {
            var mapping = (JsonObject)featureMappings[index]!;

            if (mapping["target"]?.GetValue<string>() == "waypoint"
                && mapping["value"]?.GetValue<string>() is "Player_1_Start" or "Player_2_Start")
            {
                featureMappings.RemoveAt(index);
            }
        }

        var path = Path.Combine(Path.GetDirectoryName(manifestPath)!, SlotManifestName);
        File.WriteAllText(path, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return path;
    }

    private static string NewScratch()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "skirmish-start-height", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        return scratch;
    }

    private static void Cleanup(string scratch)
    {
        if (Directory.Exists(scratch))
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private sealed record SlotMeasurement(
        string Faction,
        double StartZ,
        double StartTerrain,
        bool HasBuilding,
        double BuildingZ,
        double BuildingTerrain,
        bool HasUnit,
        double UnitZ,
        double UnitTerrain,
        double UnitClearance);

    private sealed record StartRunMeasurement(int Frame, SlotMeasurement Usa, SlotMeasurement Gla, double? EditorWaypointZ);
}
