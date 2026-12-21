using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Tests.Data;
using Veldrid;
using Veldrid.Vk;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in one-package-per-process sampler for generated Sedan map packages: static sizes and
/// counts from the manifest, package read time, in-game load time, GPU and managed memory,
/// renderer counters and frame times at two fixed cameras. Writes one JSON sample; a later
/// aggregation script compares kit-off and kit-on medians and spread.
/// </summary>
internal static partial class BuildingKitLoadMeasure
{
    private const int FrameSize = 1600;

    // Camera shots are authored in legacy game units; the tactical view takes meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const int AimPasses = 2;
    private const int AimFramesPerPass = 3;
    private const int WarmFrames = 30;
    private const int MeasuredFrames = 120;
    private const int PackageReadCount = 5;

    private static readonly LoadCamera[] Cameras =
    [
        new("aerial", 4500d, -0.6283d, new Vector2(1804.462f, 1804.4622f)),
        new("town-closeup", 700d, null, new Vector2(1580f, 600f)),
    ];

    internal static void Sample()
    {
        var package = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.PackageVariable)?.Trim();
        var output = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.OutputVariable)?.Trim();
        var label = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.LabelVariable)?.Trim();
        var frames = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.FramesVariable)?.Trim();
        var extraCameraValue = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.ExtraCameraVariable)?.Trim();
        var baseline = Environment.GetEnvironmentVariable(BuildingKitLoadMeasureFactAttribute.BaselineVariable)?.Trim();

        Assert.False(string.IsNullOrWhiteSpace(package), $"Missing {BuildingKitLoadMeasureFactAttribute.PackageVariable}.");
        Assert.False(string.IsNullOrWhiteSpace(output), $"Missing {BuildingKitLoadMeasureFactAttribute.OutputVariable}.");
        Assert.False(File.Exists(output!), $"Refusing to overwrite the existing measurement sample: {output}.");

        object sample = string.IsNullOrWhiteSpace(baseline)
            ? Measure(package!, label, frames, extraCameraValue)
            : MeasurePaired(baseline, package!, label, frames);

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output!))!);
        File.WriteAllText(output!, JsonSerializer.Serialize(sample, options));
    }

    private static PairedLoadSample MeasurePaired(string baseline, string target, string? label, string? frames)
    {
        const int alternationCount = 4;
        var orders = new string[alternationCount];
        var baselineLoads = new double[alternationCount];
        var targetLoads = new double[alternationCount];
        var gpuAfterFirst = new long?[alternationCount];
        var gpuAfterSecond = new long?[alternationCount];
        var cameraSamples = Cameras.Select(camera => new PairedCameraSample(
            camera.Name,
            new double[alternationCount],
            new double[alternationCount],
            new double[alternationCount],
            new double[alternationCount],
            new int[alternationCount],
            new int[alternationCount])).ToArray();
        var userData = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userData);
        try
        {
            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userData },
                window: null);

            // The first LoadMap of every process is JIT-cold; warm it up untimed so no
            // recorded load carries that cost.
            game.LoadMap(baseline, [], GameType.SinglePlayer);

            for (var alternation = 0; alternation < alternationCount; alternation++)
            {
                var baselineFirst = alternation % 2 == 0;
                orders[alternation] = baselineFirst ? "baseline" : "target";
                var firstPackage = baselineFirst ? baseline : target;
                var secondPackage = baselineFirst ? target : baseline;
                var firstStart = Stopwatch.GetTimestamp();
                game.LoadMap(firstPackage, [], GameType.SinglePlayer);
                var firstLoadMs = ElapsedMs(firstStart);
                gpuAfterFirst[alternation] = GpuAllocatedBytes(game.GraphicsDevice);
                MeasurePairedCameras(game, cameraSamples, alternation, baselineFirst, frames, label, "first");

                var secondStart = Stopwatch.GetTimestamp();
                game.LoadMap(secondPackage, [], GameType.SinglePlayer);
                var secondLoadMs = ElapsedMs(secondStart);
                gpuAfterSecond[alternation] = GpuAllocatedBytes(game.GraphicsDevice);
                MeasurePairedCameras(game, cameraSamples, alternation, !baselineFirst, frames, label, "second");

                if (baselineFirst)
                {
                    baselineLoads[alternation] = firstLoadMs;
                    targetLoads[alternation] = secondLoadMs;
                }
                else
                {
                    targetLoads[alternation] = firstLoadMs;
                    baselineLoads[alternation] = secondLoadMs;
                }
            }
        }
        finally
        {
            Directory.Delete(userData, true);
        }

        return new PairedLoadSample(label, target, baseline, DateTimeOffset.Now, alternationCount,
            orders, new PairedLoads(baselineLoads, targetLoads), gpuAfterFirst, gpuAfterSecond, cameraSamples);
    }

    private static void MeasurePairedCameras(
        Game game,
        IReadOnlyList<PairedCameraSample> samples,
        int alternation,
        bool baseline,
        string? frames,
        string? label,
        string phase)
    {
        var fileStem = $"{(string.IsNullOrWhiteSpace(label) ? "package" : label)}-{alternation + 1}-{phase}";
        for (var index = 0; index < Cameras.Length; index++)
        {
            var measured = MeasureCamera(game, Cameras[index], frames, fileStem);
            var sample = samples[index];
            if (baseline)
            {
                sample.BaselineMedianFrameMs[alternation] = measured.MedianFrameMs;
                sample.BaselineP95FrameMs[alternation] = measured.P95FrameMs;
                sample.BaselineDrawCalls[alternation] = measured.DrawCalls;
            }
            else
            {
                sample.TargetMedianFrameMs[alternation] = measured.MedianFrameMs;
                sample.TargetP95FrameMs[alternation] = measured.P95FrameMs;
                sample.TargetDrawCalls[alternation] = measured.DrawCalls;
            }
        }
    }

    private static LoadSample Measure(string package, string? label, string? frames, string? extraCameraValue)
    {
        var extraCamera = string.IsNullOrWhiteSpace(frames) || string.IsNullOrWhiteSpace(extraCameraValue)
            ? null
            : ParseExtraCamera(extraCameraValue);
        var statics = MeasureStatic(package);
        var (packageReadMs, packageReadMedianMs, model) = MeasurePackageReads(package);
        var segments = model.Buildings is { } buildings
            ? buildings.MeshChunks.SelectMany(chunk => chunk.Segments).ToArray()
            : Array.Empty<BuildingMeshSegment>();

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

            var loadStart = Stopwatch.GetTimestamp();
            game.LoadMap(package, [], GameType.SinglePlayer);
            var mapLoadMs = ElapsedMs(loadStart);

            var allocatedDuringLoadBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBeforeBytes;
            var gen0DuringLoad = GC.CollectionCount(0) - gen0BeforeLoad;
            var gen1DuringLoad = GC.CollectionCount(1) - gen1BeforeLoad;
            var gen2DuringLoad = GC.CollectionCount(2) - gen2BeforeLoad;
            var gpuAfterLoadBytes = GpuAllocatedBytes(game.GraphicsDevice);
            long? gpuDeltaBytes = gpuBeforeLoadBytes is { } before && gpuAfterLoadBytes is { } after ? after - before : null;

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var managedAfterLoadBytes = GC.GetTotalMemory(false);
            var process = Process.GetCurrentProcess();

            var fileStem = string.IsNullOrWhiteSpace(label) ? "package" : label!;
            var cameras = Cameras
                .Select(camera => MeasureCamera(game, camera, frames, fileStem))
                .ToArray();
            if (extraCamera is not null)
            {
                CaptureExtraCamera(game, extraCamera, frames!, fileStem);
            }

            return new LoadSample(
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
                cameras);
        }
        finally
        {
            Directory.Delete(userData, true);
        }
    }

    private static LoadCamera ParseExtraCamera(string value)
    {
        const string expected = "name:height:pitch:lookAtX:lookAtY";
        var parts = value.Split(':');
        if (parts.Length != 5 || string.IsNullOrWhiteSpace(parts[0]))
        {
            Assert.Fail($"Invalid extra camera value '{value}'. Expected format: {expected}.");
            return null!;
        }

        var heightValid = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height);
        var pitchValid = parts[2].Length == 0 ||
                         double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        var lookAtXValid = double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var lookAtX);
        var lookAtYValid = double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var lookAtY);
        if (!heightValid || !pitchValid || !lookAtXValid || !lookAtYValid)
        {
            Assert.Fail($"Invalid extra camera value '{value}'. Expected format: {expected}.");
            return null!;
        }

        double? pitch = parts[2].Length == 0
            ? null
            : double.Parse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture);
        return new LoadCamera(parts[0], height, pitch, new Vector2((float)lookAtX, (float)lookAtY));
    }

    private static void CaptureExtraCamera(Game game, LoadCamera camera, string frames, string fileStem)
    {
        for (var pass = 0; pass < AimPasses; pass++)
        {
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SnapHeightAboveGround((float)camera.Height * S);
            if (camera.Pitch is { } pitch)
            {
                view.SetPitch((float)pitch);
            }

            view.LookAt(new Vector3(camera.LookAt * S, 0f));
            for (var frame = 0; frame < AimFramesPerPass; frame++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                game.Render();
            }
        }

        Directory.CreateDirectory(frames);
        FrameCapturer.CaptureToPng(
            game.GraphicsDevice,
            game.Panel.Framebuffer.ColorTargets[0].Target,
            Path.Combine(frames, $"{fileStem}-{camera.Name}.png"));
    }

    private static StaticSample MeasureStatic(string package)
    {
        var files = Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories).ToArray();
        var buildingsRoot = Path.Combine(package, "buildings");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
        // Plain packages omit buildings.textures and building-free packages omit buildings itself.
        var hasBuildings = manifest.RootElement.TryGetProperty("buildings", out var buildings) && buildings.ValueKind == JsonValueKind.Object;

        var chunks = new List<MeshChunkSample>();
        if (hasBuildings && buildings.TryGetProperty("meshChunks", out var meshChunks))
        {
            foreach (var chunk in meshChunks.EnumerateArray())
            {
                var vertices = chunk.GetProperty("vertexCount").GetInt32();
                chunks.Add(new MeshChunkSample(
                    chunk.GetProperty("chunkX").GetInt32(),
                    chunk.GetProperty("chunkY").GetInt32(),
                    chunk.GetProperty("byteLength").GetInt64(),
                    chunk.GetProperty("segmentCount").GetInt32(),
                    vertices,
                    vertices / 3));
            }
        }

        var textures = new List<TextureFileSample>();
        long textureBytes = 0;
        long textureGpuBytesWithMips = 0;
        if (hasBuildings && buildings.TryGetProperty("textures", out var manifestTextures))
        {
            foreach (var texture in manifestTextures.EnumerateArray())
            {
                var width = texture.GetProperty("width").GetInt32();
                var height = texture.GetProperty("height").GetInt32();
                textures.Add(new TextureFileSample(
                    texture.GetProperty("name").GetString()!,
                    width,
                    height,
                    texture.GetProperty("encoding").GetString()!,
                    texture.GetProperty("byteLength").GetInt64()));

                if (texture.GetProperty("encoding").GetString() == MapPackageFormat.EncodingRgba8)
                {
                    textureBytes += texture.GetProperty("byteLength").GetInt64();
                    textureGpuBytesWithMips += (long)width * height * 4 * 4 / 3;
                }
            }
        }

        return new StaticSample(
            files.Sum(file => new FileInfo(file).Length),
            files.Length,
            Directory.Exists(buildingsRoot)
                ? Directory.EnumerateFiles(buildingsRoot, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length)
                : 0,
            chunks,
            chunks.Sum(chunk => chunk.Segments),
            chunks.Sum(chunk => chunk.Triangles),
            chunks.Sum(chunk => chunk.Vertices),
            textures,
            textureBytes,
            textureGpuBytesWithMips);
    }

    private static (List<double> ReadMs, double MedianMs, MapInterchange Model) MeasurePackageReads(string package)
    {
        var readMs = new List<double>(PackageReadCount);
        for (var index = 0; index < 2; index++)
        {
            _ = new PackageReader(package).Read();
        }

        MapInterchange first = null!;

        for (var index = 0; index < PackageReadCount; index++)
        {
            var start = Stopwatch.GetTimestamp();
            var model = new PackageReader(package).Read();
            readMs.Add(ElapsedMs(start));

            if (index == 0)
            {
                first = model;
            }
        }

        return (readMs, Median(readMs.OrderBy(value => value).ToArray()), first);
    }

    private static CameraSample MeasureCamera(Game game, LoadCamera camera, string? frames, string fileStem)
    {
        for (var pass = 0; pass < AimPasses; pass++)
        {
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SnapHeightAboveGround((float)camera.Height * S);
            if (camera.Pitch is { } pitch)
            {
                view.SetPitch((float)pitch);
            }

            view.LookAt(new Vector3(camera.LookAt * S, 0f));
            for (var frame = 0; frame < AimFramesPerPass; frame++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                game.Render();
            }
        }

        for (var frame = 0; frame < WarmFrames; frame++)
        {
            game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
            game.Render();
        }

        var frameMs = new double[MeasuredFrames];
        for (var frame = 0; frame < MeasuredFrames; frame++)
        {
            game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
            var start = Stopwatch.GetTimestamp();
            game.Render();
            game.GraphicsDevice.WaitForIdle();
            frameMs[frame] = ElapsedMs(start);
        }

        var statistics = game.Graphics.RenderStatistics;
        var drawCalls = statistics.DrawCalls;
        var itemsOpaque = statistics.ItemsOpaque;
        var itemsShadow = statistics.ItemsShadow;
        var indexBufferBinds = statistics.IndexBufferBinds;
        var instancedDrawCalls = statistics.InstancedDrawCalls;

        if (frames is { } directory)
        {
            Directory.CreateDirectory(directory);
            FrameCapturer.CaptureToPng(
                game.GraphicsDevice,
                game.Panel.Framebuffer.ColorTargets[0].Target,
                Path.Combine(directory, $"{fileStem}-{camera.Name}.png"));
        }

        var sorted = frameMs.OrderBy(value => value).ToArray();
        return new CameraSample(
            camera.Name,
            camera.Height,
            camera.Pitch,
            camera.LookAt.X,
            camera.LookAt.Y,
            drawCalls,
            itemsOpaque,
            itemsShadow,
            indexBufferBinds,
            instancedDrawCalls,
            frameMs,
            Median(sorted),
            sorted[PercentileIndex(sorted.Length, 0.95)],
            sorted[0],
            sorted[^1]);
    }

    // GPU memory bookkeeping must never fail the run: a different backend, a renamed private
    // field, or a reflection failure all downgrade to a null sample instead of an exception.
    private static long? GpuAllocatedBytes(GraphicsDevice device)
    {
        try
        {
            if (device is not VkGraphicsDevice vk || vk.MemoryManager is not { } manager)
            {
                return null;
            }

            var field = typeof(VkDeviceMemoryManager).GetField("_totalAllocatedBytes", BindingFlags.NonPublic | BindingFlags.Instance);
            return field?.GetValue(manager) is ulong value ? (long)value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static double ElapsedMs(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    private static double Median(double[] sorted) =>
        sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2d;

    private static int PercentileIndex(int count, double fraction)
    {
        var index = (int)Math.Ceiling(fraction * count) - 1;
        return Math.Clamp(index, 0, count - 1);
    }

    internal sealed record LoadCamera(string Name, double Height, double? Pitch, Vector2 LookAt);

    private sealed record StaticSample(
        long PackageBytes,
        int PackageFileCount,
        long BuildingsBytes,
        IReadOnlyList<MeshChunkSample> MeshChunks,
        int SegmentCount,
        int Triangles,
        int Vertices,
        IReadOnlyList<TextureFileSample> TextureFiles,
        long TextureBytes,
        long TextureGpuBytesWithMips);

    private sealed record MeshChunkSample(int ChunkX, int ChunkY, long Bytes, int Segments, int Vertices, int Triangles);

    private sealed record TextureFileSample(string Name, int Width, int Height, string Encoding, long Bytes);

    private sealed record CameraSample(
        string Name,
        double Height,
        double? Pitch,
        double LookAtX,
        double LookAtY,
        int DrawCalls,
        int ItemsOpaque,
        int ItemsShadow,
        int IndexBufferBinds,
        int InstancedDrawCalls,
        IReadOnlyList<double> FrameMs,
        double MedianFrameMs,
        double P95FrameMs,
        double MinFrameMs,
        double MaxFrameMs);

    private sealed record LoadSample(
        string? Label,
        string Package,
        DateTimeOffset GeneratedAtLocal,
        long PackageBytes,
        int PackageFileCount,
        long BuildingsBytes,
        IReadOnlyList<MeshChunkSample> MeshChunks,
        int SegmentCount,
        int Triangles,
        int Vertices,
        IReadOnlyList<TextureFileSample> TextureFiles,
        long TextureBytes,
        long TextureGpuBytesWithMips,
        IReadOnlyList<double> PackageReadMs,
        double PackageReadMedianMs,
        int BuildingTriangles,
        int SurfaceTriangles,
        int KitTriangles,
        int BuildingSegmentCount,
        double GameBootMs,
        double MapLoadMs,
        long ManagedBeforeLoadBytes,
        long ManagedAfterLoadBytes,
        long ManagedDeltaBytes,
        long AllocatedBeforeBytes,
        long AllocatedDuringLoadBytes,
        int Gen0BeforeLoad,
        int Gen1BeforeLoad,
        int Gen2BeforeLoad,
        int Gen0DuringLoad,
        int Gen1DuringLoad,
        int Gen2DuringLoad,
        long? GpuBeforeLoadBytes,
        long? GpuAfterLoadBytes,
        long? GpuDeltaBytes,
        long WorkingSetAfterLoadBytes,
        long PeakWorkingSetBytes,
        IReadOnlyList<CameraSample> Cameras);

    private sealed record PairedLoads(IReadOnlyList<double> BaselineMs, IReadOnlyList<double> TargetMs);

    private sealed record PairedCameraSample(
        string Name,
        double[] BaselineMedianFrameMs,
        double[] TargetMedianFrameMs,
        double[] BaselineP95FrameMs,
        double[] TargetP95FrameMs,
        int[] BaselineDrawCalls,
        int[] TargetDrawCalls);

    private sealed record PairedLoadSample(
        string? Label,
        string Package,
        string BaselinePackage,
        DateTimeOffset GeneratedAtLocal,
        int Alternations,
        IReadOnlyList<string> Order,
        PairedLoads Loads,
        IReadOnlyList<long?> GpuAfterFirstLoadBytes,
        IReadOnlyList<long?> GpuAfterSecondLoadBytes,
        IReadOnlyList<PairedCameraSample> Cameras);
}
