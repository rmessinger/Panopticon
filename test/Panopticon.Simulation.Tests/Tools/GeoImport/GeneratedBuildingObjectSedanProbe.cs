using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

// WP1098 opt-in probe on a generated Sedan package: load, logic tick, render cost, object and
// partition counts, plus one force-fire capture. Runs only when WP1098_PROBE_PACKAGE and
// WP1098_PROBE_OUT are set; WP1098_PROBE_PNG names the capture.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingObjectSedanProbe
{
    private const int WarmTicks = 30;
    private const int MeasuredTicks = 120;
    private const int PackageReads = 5;

    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void Probe()
    {
        var package = Environment.GetEnvironmentVariable("WP1098_PROBE_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1098_PROBE_OUT")?.Trim();
        var png = Environment.GetEnvironmentVariable("WP1098_PROBE_PNG")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var readMs = new double[PackageReads];
        for (var i = 0; i < PackageReads; i++)
        {
            var start = Stopwatch.GetTimestamp();
            _ = new PackageReader(package).Read();
            readMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1098-probe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);
        using var game = new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        var loadStart = Stopwatch.GetTimestamp();
        game.LoadMap(package, [], GameType.SinglePlayer);
        var loadMs = Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
        game.EnableFixedLogicTimestep();

        var objects = game.Scene3D.GameObjects.Objects.ToList();
        var buildingObjects = objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();
        var partition = game.PartitionCellManager;

        for (var i = 0; i < WarmTicks; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var tickMs = new double[MeasuredTicks];
        for (var i = 0; i < MeasuredTicks; i++)
        {
            var start = Stopwatch.GetTimestamp();
            game.Update(Array.Empty<InputMessage>());
            tickMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var camera = CameraFor(buildingObjects.First(), new Vector3(-700f, -700f, 500f));
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));
        var renderMs = new double[MeasuredTicks];
        for (var i = 0; i < WarmTicks + MeasuredTicks; i++)
        {
            game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
            var start = Stopwatch.GetTimestamp();
            game.Render();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i >= WarmTicks)
            {
                renderMs[i - WarmTicks] = elapsed;
            }
        }

        var target = buildingObjects.First();
        var attacker = game.PlayerManager.NeutralPlayer;
        var ranger = game.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger");
        var unit = game.Scene3D.GameObjects.CreateObject(ranger, attacker);
        // Runtime meters: the ranger's rifle reaches about 30.5 m, so 40 m keeps the attacker in range.
        var spot = target.Translation + new Vector3(40f, 0f, 0f);
        spot.Z = game.TerrainLogic.HeightMap.GetHeight(spot.X, spot.Y);
        unit.UpdateTransform(spot, null);
        for (var i = 0; i < 30; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        attacker.SelectUnits(new[] { unit });
        var order = new Order(game.Scene3D.GetPlayerIndex(attacker), OrderType.ForceAttackObject);
        order.AddObjectIdArgument(target.Id);
        new OrderProcessor(game).Process([order]);

        var hits = ((GeneratedBuildingBody)target.BodyModule).Hits;
        for (var i = 0; i < 900 && hits.Count == 0; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var body = (GeneratedBuildingBody)target.BodyModule;
        attacker.SelectUnits(new[] { target });
        Assert.True(target.IsSelected);
        Assert.False(target.IsKindOf(ObjectKinds.HasHealthBar));
        var captureCamera = CameraFor(target, new Vector3(-250f, -350f, 260f));
        game.Scene3D.Camera.SetLookAt(captureCamera.Eye, captureCamera.Look, Vector3.UnitZ);
        var camera3D = game.Scene3D.Camera;
        var boxRect = ScreenBounds(camera3D, BoxCorners(target));
        var meshRect = ScreenBounds(camera3D, RenderedVertices(package, ((GeneratedBuildingBody)target.BodyModule).SourceId));
        game.Scene3D.SelectionGui.SelectionRectangle = new Rectangle(
            (int)Math.Floor(boxRect.MinX),
            (int)Math.Floor(boxRect.MinY),
            (int)Math.Ceiling(boxRect.MaxX - boxRect.MinX),
            (int)Math.Ceiling(boxRect.MaxY - boxRect.MinY));
        game.Scene3D.SelectionGui.SelectionBoxVisible = true;
        game.Render();
        if (!string.IsNullOrWhiteSpace(png))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
            Assert.False(File.Exists(png), $"Refusing to overwrite {png}.");
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, png);
        }

        var report = new
        {
            buildingObjects = buildingObjects.Count,
            liveObjectList = objects.Count,
            sleepyUpdateModules = SleepyUpdateModuleCount(game.GameLogic),
            partitionCells = partition.NumCellsX * partition.NumCellsY,
            packageReadMedianMs = Median(readMs),
            mapLoadMs = loadMs,
            logicTickMeanMs = Mean(tickMs),
            logicTickMedianMs = Median(tickMs),
            renderMeanMs = Mean(renderMs),
            renderMedianMs = Median(renderMs),
            renderP95Ms = Percentile(renderMs, 0.95),
            forceFireHits = body.Hits.Count,
            firstImpact = body.Hits.Count > 0 ? body.Hits[0].ImpactPosition?.ToString() : null,
            buildingBase = target.Translation.ToString(),
            buildingBoxHalfExtents = $"{target.Geometry.Shapes[0].MajorRadius:F3} x {target.Geometry.Shapes[0].MinorRadius:F3}",
            buildingBoxHeight = target.Geometry.Shapes[0].Height,
            selectionBoxScreen = $"{boxRect.MinX:F1},{boxRect.MinY:F1} - {boxRect.MaxX:F1},{boxRect.MaxY:F1}",
            renderedMeshScreen = $"{meshRect.MinX:F1},{meshRect.MinY:F1} - {meshRect.MaxX:F1},{meshRect.MaxY:F1}",
            capture = png,
            userRoot,
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static List<Vector3> BoxCorners(GameObject building)
    {
        var shape = building.Geometry.Shapes[0];
        var rotation = building.Transform.Rotation;
        var corners = new List<Vector3>();
        foreach (var sx in new[] { -1f, 1f })
        {
            foreach (var sy in new[] { -1f, 1f })
            {
                foreach (var sz in new[] { 0f, 1f })
                {
                    var local = new Vector3(sx * shape.MajorRadius, sy * shape.MinorRadius, sz * shape.Height);
                    corners.Add(building.Translation + Vector3.Transform(local, rotation));
                }
            }
        }

        return corners;
    }

    // Mesh vertices of the building's parts, read from the package in runtime meters.
    private static List<Vector3> RenderedVertices(string package, string identity)
    {
        var layer = new PackageReader(package).Read().Buildings!;
        var chunks = RuntimeBridge.MaterializeBuildingMeshes(layer);
        var match = layer.Buildings.Single(b => GeneratedBuildingObjects.IdentityOf(b) == identity);
        var vertices = new List<Vector3>();
        foreach (var part in match.Parts)
        {
            var chunk = chunks.Single(c => c.ChunkX == part.ChunkX && c.ChunkY == part.ChunkY);
            foreach (var range in part.MeshRanges ?? [])
            {
                var segment = chunk.Segments[range.SegmentIndex];
                for (var i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i++)
                {
                    var v = segment.Vertices[(int)segment.Indices[i]];
                    vertices.Add(new Vector3((float)v.X, (float)v.Y, (float)v.Z));
                }
            }
        }

        return vertices;
    }

    private static (float MinX, float MinY, float MaxX, float MaxY) ScreenBounds(Camera camera, IEnumerable<Vector3> points)
    {
        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;
        foreach (var point in points)
        {
            var screen = camera.WorldToScreenPoint(point);
            minX = Math.Min(minX, screen.X);
            minY = Math.Min(minY, screen.Y);
            maxX = Math.Max(maxX, screen.X);
            maxY = Math.Max(maxY, screen.Y);
        }

        return (minX, minY, maxX, maxY);
    }

    private static (Vector3 Eye, Vector3 Look) CameraFor(GameObject building, Vector3 offset)
    {
        var look = building.Translation + new Vector3(0f, 0f, 20f);
        return (look + offset, look);
    }

    private static int SleepyUpdateModuleCount(GameLogic logic)
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var sleepy = typeof(GameLogic).GetField("_sleepyUpdates", Flags)!.GetValue(logic)!;
        var inner = (System.Collections.IList)sleepy.GetType().GetField("_inner", Flags)!.GetValue(sleepy)!;
        return inner.Count;
    }

    private static double Mean(double[] values) => values.Average();

    private static double Median(double[] values) => Percentile(values, 0.5);

    private static double Percentile(double[] values, double fraction)
    {
        var ordered = values.OrderBy(v => v).ToArray();
        var position = (ordered.Length - 1) * fraction;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        return ordered[lower] + ((ordered[upper] - ordered[lower]) * (position - lower));
    }
}
