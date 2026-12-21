using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics.Rendering;
using Panopticon.Logic.Object;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in discovery probe for generated Sedan packages. Runs the same single real LoadMap as
/// <see cref="BuildingKitLoadMeasure.Sample"/>, then measures and captures an arbitrary camera set
/// and records runtime object, navigation, terrain, minimap and camera facts. Test-only; no
/// production behaviour changes. The default camera set is the existing Sample pair.
/// </summary>
internal static partial class BuildingKitLoadMeasure
{
    internal const string DiscoveryCamerasVariable = "PANOPTICON_R6_LOAD_MEASURE_DISCOVERY_CAMERAS";

    private const string DiscoveryCameraFormat = "name:height:pitch:lookAtX:lookAtY";

    internal static void SampleDiscovery()
    {
        var package = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.PackageVariable)?.Trim();
        var output = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.OutputVariable)?.Trim();
        var label = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.LabelVariable)?.Trim();
        var frames = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.FramesVariable)?.Trim();
        var cameraValue = Environment.GetEnvironmentVariable(DiscoveryCamerasVariable);

        Assert.False(string.IsNullOrWhiteSpace(package), $"Missing {BuildingKitLoadMeasureFactAttribute.PackageVariable}.");
        Assert.False(string.IsNullOrWhiteSpace(output), $"Missing {BuildingKitLoadMeasureFactAttribute.OutputVariable}.");
        Assert.False(string.IsNullOrWhiteSpace(frames), $"Discovery captures every camera; set {BuildingKitLoadMeasureFactAttribute.FramesVariable}.");
        Assert.False(File.Exists(output!), $"Refusing to overwrite the existing measurement sample: {output}.");

        var stem = string.IsNullOrWhiteSpace(label) ? "package" : label!;
        if (!IsSafeStem(stem))
        {
            throw new ArgumentException($"Label '{stem}' must contain only letters, digits, hyphens or underscores.");
        }

        var cameras = ParseDiscoveryCameras(cameraValue);
        foreach (var camera in cameras)
        {
            var framePath = Path.Combine(frames!, $"{stem}-{camera.Name}.png");
            Assert.False(File.Exists(framePath), $"Refusing to overwrite the existing frame: {framePath}.");
        }

        var sample = MeasureDiscovery(package!, label, stem, frames!, cameras);

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output!))!);
        File.WriteAllText(output!, JsonSerializer.Serialize(sample, options));
    }

    /// <summary>
    /// Parses <c>name:height:pitch:lookAtX:lookAtY</c> entries separated by semicolons. Heights and
    /// look-at coordinates use legacy game units; an empty pitch leaves the default pitch. Blank input
    /// returns the default camera pair. Throws <see cref="ArgumentException"/> on malformed, duplicate
    /// (case-insensitive) or unsafe names.
    /// </summary>
    internal static LoadCamera[] ParseDiscoveryCameras(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Cameras.ToArray();
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cameras = new List<LoadCamera>();
        foreach (var raw in value.Split(';'))
        {
            var entry = raw.Trim();
            var parts = entry.Split(':');
            if (parts.Length != 5)
            {
                throw InvalidDiscoveryCamera(entry, "expected five ':'-separated fields");
            }

            var name = parts[0];
            if (!IsSafeStem(name))
            {
                throw InvalidDiscoveryCamera(entry, "name must contain only letters, digits, hyphens or underscores");
            }

            if (!names.Add(name))
            {
                throw InvalidDiscoveryCamera(entry, $"duplicate name '{name}'");
            }

            if (!TryParseFinite(parts[1], out var height) || height <= 0d)
            {
                throw InvalidDiscoveryCamera(entry, "height must be a finite number greater than zero");
            }

            double? pitch = null;
            if (parts[2].Length > 0)
            {
                if (!TryParseFinite(parts[2], out var pitchValue))
                {
                    throw InvalidDiscoveryCamera(entry, "pitch must be empty or a finite number");
                }

                pitch = pitchValue;
            }

            if (!TryParseFinite(parts[3], out var lookAtX) || !TryParseFinite(parts[4], out var lookAtY))
            {
                throw InvalidDiscoveryCamera(entry, "lookAtX and lookAtY must be finite numbers");
            }

            cameras.Add(new LoadCamera(name, height, pitch, new Vector2((float)lookAtX, (float)lookAtY)));
        }

        return cameras.ToArray();
    }

    private static ArgumentException InvalidDiscoveryCamera(string entry, string reason) =>
        new($"Invalid discovery camera '{entry}': {reason}. Expected {DiscoveryCameraFormat} entries separated by ';'.");

    private static bool TryParseFinite(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static bool IsSafeStem(string text) =>
        text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    private static DiscoverySample MeasureDiscovery(string package, string? label, string stem, string frames, IReadOnlyList<LoadCamera> cameras)
    {
        var statics = MeasureStatic(package);
        var (packageReadMs, packageReadMedianMs, model) = MeasurePackageReads(package);
        var segments = model.Buildings is { } buildings
            ? buildings.MeshChunks.SelectMany(chunk => chunk.Segments).ToArray()
            : Array.Empty<BuildingMeshSegment>();
        var packageFacts = DescribePackage(model);

        var userData = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userData);
        try
        {
            var bootStart = Stopwatch.GetTimestamp();
            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userData },
                window: null);
            var gameBootMs = ElapsedMs(bootStart);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var managedBeforeLoadBytes = GC.GetTotalMemory(false);
            var allocatedBeforeBytes = GC.GetAllocatedBytesForCurrentThread();
            var gen0BeforeLoad = GC.CollectionCount(0);
            var gen1BeforeLoad = GC.CollectionCount(1);
            var gen2BeforeLoad = GC.CollectionCount(2);
            var gpuBeforeLoadBytes = GpuAllocatedBytes(game.GraphicsDevice);

            // Single LoadMap for the whole process; facts below read the state this load produced.
            var loadStart = Stopwatch.GetTimestamp();
            game.LoadMap(package, [], GameType.SinglePlayer);
            var mapLoadMs = ElapsedMs(loadStart);

            var allocatedDuringLoadBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBeforeBytes;
            var gen0DuringLoad = GC.CollectionCount(0) - gen0BeforeLoad;
            var gen1DuringLoad = GC.CollectionCount(1) - gen1BeforeLoad;
            var gen2DuringLoad = GC.CollectionCount(2) - gen2BeforeLoad;
            var gpuAfterLoadBytes = GpuAllocatedBytes(game.GraphicsDevice);
            long? gpuDeltaBytes = gpuBeforeLoadBytes is { } before && gpuAfterLoadBytes is { } after ? after - before : null;

            var runtimeFacts = DescribeRuntime(game);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var managedAfterLoadBytes = GC.GetTotalMemory(false);
            var process = Process.GetCurrentProcess();

            var cameraSamples = new List<CameraSample>(cameras.Count);
            var cameraFacts = new List<DiscoveryCameraFacts>(cameras.Count);
            foreach (var camera in cameras)
            {
                cameraSamples.Add(MeasureCamera(game, camera, frames, stem));
                cameraFacts.Add(DescribeCamera(game, camera, Path.Combine(frames, $"{stem}-{camera.Name}.png")));
            }

            var load = new LoadSample(
                label,
                package,
                DateTimeOffset.Now,
                statics.PackageBytes,
                statics.PackageFileCount,
                statics.BuildingsBytes,
                statics.MeshChunks,
                statics.SegmentCount,
                statics.Triangles,
                statics.Vertices,
                statics.TextureFiles,
                statics.TextureBytes,
                statics.TextureGpuBytesWithMips,
                packageReadMs,
                packageReadMedianMs,
                segments.Sum(segment => segment.Indices.Count / 3),
                segments.Where(segment => segment.MaterialVariant < GeneratedBuildingMaterialVariants.SurfaceVariantCount).Sum(segment => segment.Indices.Count / 3),
                segments.Where(segment => segment.MaterialVariant >= GeneratedBuildingMaterialVariants.SurfaceVariantCount).Sum(segment => segment.Indices.Count / 3),
                segments.Length,
                gameBootMs,
                mapLoadMs,
                managedBeforeLoadBytes,
                managedAfterLoadBytes,
                managedAfterLoadBytes - managedBeforeLoadBytes,
                allocatedBeforeBytes,
                allocatedDuringLoadBytes,
                gen0BeforeLoad,
                gen1BeforeLoad,
                gen2BeforeLoad,
                gen0DuringLoad,
                gen1DuringLoad,
                gen2DuringLoad,
                gpuBeforeLoadBytes,
                gpuAfterLoadBytes,
                gpuDeltaBytes,
                process.WorkingSet64,
                process.PeakWorkingSet64,
                cameraSamples);

            return new DiscoverySample(
                label,
                package,
                DateTimeOffset.Now,
                load,
                new DiscoveryFacts(packageFacts, runtimeFacts, cameraFacts));
        }
        finally
        {
            Directory.Delete(userData, true);
        }
    }

    private static PackageDiscoveryFacts DescribePackage(MapInterchange model)
    {
        var polygonTriggers = MapFile.FromInterchange(model).PolygonTriggers;
        return new PackageDiscoveryFacts(
            model.Objects?.Objects.Count ?? 0,
            model.Buildings?.Buildings.Count ?? 0,
            model.TerrainOverlays?.Overlays.Count ?? 0,
            polygonTriggers?.Triggers.Count(trigger => trigger.IsWater) ?? 0,
            model.Layout.LatticeWidth,
            model.Layout.LatticeHeight,
            model.Layout.ChunksX,
            model.Layout.ChunksY,
            model.Layout.Border,
            model.Layout.MapArea);
    }

    private static RuntimeDiscoveryFacts DescribeRuntime(Game game)
    {
        var scene = game.Scene3D;
        var objects = scene.GameObjects.Objects.ToArray();
        var heightMap = scene.Terrain.HeightMap;
        var navigation = scene.Navigation;
        var cells = navigation.BuildPassabilitySnapshot().Cells;
        var passable = cells.Count(cell => cell != 0);
        var minimap = scene.RadarDrawUtil.GetMinimapRectangle(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        var gameData = game.AssetStore.GameData.Current;
        var mapFile = scene.MapFile;
        var byDefinition = CountByDefinition(objects.Select(obj => obj.Definition.Name));

        return new RuntimeDiscoveryFacts(
            objects.Length,
            objects.Count(obj => obj.BodyModule is GeneratedBuildingBody),
            CountTrees(byDefinition),
            TreeDefinitionRule,
            byDefinition,
            objects.Length == 0 ? 0u : objects.Max(obj => obj.Id.Index),
            heightMap.Width,
            heightMap.Height,
            heightMap.MaxXCoordinate,
            heightMap.MaxYCoordinate,
            navigation.GridWidth,
            navigation.GridHeight,
            cells.Length,
            passable,
            cells.Length - passable,
            mapFile.TerrainOverlays?.Overlays.Count ?? 0,
            mapFile.PolygonTriggers?.Triggers.Count(trigger => trigger.IsWater) ?? 0,
            minimap is { } rect ? new Rect(rect.X, rect.Y, rect.Width, rect.Height) : null,
            minimap is { Width: > 0, Height: > 0 },
            gameData.ShroudOn,
            gameData.FogOfWarOn,
            "GameData INI global defaults, not a played skirmish");
    }

    /// <summary>
    /// Records what the requested shot asked for next to what the camera ended on. Read after the
    /// measured frames, so the values reflect the state the PNG was captured from.
    /// </summary>
    private static DiscoveryCameraFacts DescribeCamera(Game game, LoadCamera camera, string framePath)
    {
        var scene = game.Scene3D;
        var view = scene.TacticalView;
        var lens = scene.Camera;
        var heightMap = scene.Terrain.HeightMap;

        var requestedHeightMeters = camera.Height * S;
        var requestedTarget = new Vector2(camera.LookAt.X * S, camera.LookAt.Y * S);
        var actualTarget = new Vector2(lens.Target.X, lens.Target.Y);
        var viewPoint = view.Position;

        // Approximate: camera Z above the terrain under the tactical view point. Zoom eases toward
        // the snapped height, so this is not the engine's exact height-above-ground value.
        var approximateHeightMeters = lens.Position.Z - heightMap.GetHeight(viewPoint.X, viewPoint.Y);

        return new DiscoveryCameraFacts(
            camera.Name,
            camera.Height,
            requestedHeightMeters,
            camera.Pitch,
            camera.LookAt.X,
            camera.LookAt.Y,
            Point2.From(requestedTarget),
            heightMap.GetTilePosition(requestedTarget) is not null,
            Point3.From(lens.Position),
            Point3.From(lens.Target),
            Vector2.Distance(requestedTarget, actualTarget),
            heightMap.GetTilePosition(actualTarget) is not null,
            Point3.From(viewPoint),
            view.Pitch,
            view.Angle,
            view.Zoom,
            view.MaxHeightAboveGround,
            approximateHeightMeters,
            approximateHeightMeters - requestedHeightMeters,
            lens.NearPlaneDistance,
            lens.FarPlaneDistance,
            framePath);
    }

    private sealed record Point2(double X, double Y)
    {
        public static Point2 From(Vector2 value) => new(value.X, value.Y);
    }

    private sealed record Point3(double X, double Y, double Z)
    {
        public static Point3 From(Vector3 value) => new(value.X, value.Y, value.Z);
    }

    private sealed record Rect(int X, int Y, int Width, int Height);

    /// <summary>
    /// Legacy tree template names present in the Sedan package. ObjectKinds.Tree does not
    /// identify these objects in this map, so trees are counted by exact definition name.
    /// </summary>
    internal static readonly string[] TreeDefinitionNames = ["TreeBirch01", "TreeMaple1", "TreeOak1"];

    internal const string TreeDefinitionRule = "exact legacy definition names: TreeBirch01, TreeMaple1, TreeOak1";

    /// <summary>
    /// Counts live objects per definition name, sorted ordinally by name, so the output totals
    /// reconcile with the live object count. Takes names only, so no object kind can influence it.
    /// </summary>
    internal static DefinitionCount[] CountByDefinition(IEnumerable<string> definitionNames) =>
        definitionNames
            .GroupBy(name => name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new DefinitionCount(group.Key, group.Count()))
            .ToArray();

    internal static int CountTrees(IEnumerable<DefinitionCount> counts) =>
        counts.Where(count => TreeDefinitionNames.Contains(count.Definition, StringComparer.Ordinal))
            .Sum(count => count.Count);

    internal sealed record DefinitionCount(string Definition, int Count);

    private sealed record PackageDiscoveryFacts(
        int ObjectCount,
        int GeneratedBuildingCount,
        int TerrainOverlayCount,
        int WaterTriggerCount,
        int LatticeWidth,
        int LatticeHeight,
        int ChunksX,
        int ChunksY,
        int Border,
        long MapArea);

    private sealed record RuntimeDiscoveryFacts(
        int ObjectCount,
        int GeneratedBuildingCount,
        int TreeObjectCount,
        string TreeDefinitionRule,
        IReadOnlyList<DefinitionCount> ObjectsByDefinition,
        uint MaxObjectIdIndex,
        int HeightMapWidth,
        int HeightMapHeight,
        float HeightMapMaxX,
        float HeightMapMaxY,
        int NavigationWidth,
        int NavigationHeight,
        int NavigationCellCount,
        int NavigationPassableCellCount,
        int NavigationImpassableCellCount,
        int TerrainOverlayCount,
        int WaterTriggerCount,
        Rect? MinimapRectangle,
        bool HasUsableMinimapRectangle,
        bool ShroudOn,
        bool FogOfWarOn,
        string ShroudAndFogScope);

    private sealed record DiscoveryCameraFacts(
        string Name,
        double RequestedHeightLegacyUnits,
        double RequestedHeightMeters,
        double? RequestedPitch,
        double RequestedLookAtLegacyX,
        double RequestedLookAtLegacyY,
        Point2 RequestedTargetMeters,
        bool RequestedTargetInsideLattice,
        Point3 ActualCameraPosition,
        Point3 ActualCameraTarget,
        double TargetOffsetMeters,
        bool ActualTargetInsideLattice,
        Point3 ActualTacticalViewPosition,
        float ActualPitch,
        float ActualAngle,
        float ActualZoom,
        float MaxHeightAboveGroundMeters,
        double ApproximateHeightAboveTerrainMeters,
        double ApproximateHeightErrorMeters,
        float NearPlaneDistance,
        float FarPlaneDistance,
        string FramePath);

    private sealed record DiscoveryFacts(
        PackageDiscoveryFacts Package,
        RuntimeDiscoveryFacts Runtime,
        IReadOnlyList<DiscoveryCameraFacts> Cameras);

    private sealed record DiscoverySample(
        string? Label,
        string Package,
        DateTimeOffset GeneratedAtLocal,
        LoadSample Load,
        DiscoveryFacts Discovery);
}
