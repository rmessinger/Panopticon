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
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Sav;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.Input;
using Panopticon.IO;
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

    // WP1100: section hides timed in turn on standing buildings, and renders after destruction.
    private const int SegmentUpdateSamples = 200;
    private const int PostDestructionRenders = 60;

    // WP1161: level writes timed on standing buildings, then renders with the damage tint applied.
    private const int DamageUpdateSamples = 200;
    private const int DamageRenders = 60;

    // WP1100 GIF capture: one load per wave, frames after every collapse change and after destruction.
    private const float GifLoadAmount = 40f;
    private const int GifPostDestructionFrames = 6;
    private const int GifTickLimit = 5000;

    // WP1161 evidence: load per wave on one section, and frames after the section's last change.
    private const float DamageGifLoadAmount = 10f;
    private const int DamageProgressStride = 3;

    // WP1166: loads applied to distinct buildings and repeated on one, and the cascade budget.
    private const int FirstLoadSamples = 50;
    private const int RepeatLoadSamples = 200;
    private const float ProbeLoadAmount = 40f;
    private const float ProbeCascadeAmount = 10_000_000f;
    private const int CascadeTickLimit = 100_000;
    private const int CascadeLoadLimit = 1_000;

    // Capture camera offset from the building's look point (runtime meters).
    private static readonly Vector3 CaptureOffset = new(-45f, -60f, 40f);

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

        var segmentUpdateMs = MeasureSegmentUpdates(game, buildingObjects);
        var damage = MeasureDamage(game, buildingObjects, camera);
        var meshSizes = MeshSizes(game, package);

        var target = ChooseVisibleBuilding(game, buildingObjects, CaptureOffset);
        var attacker = game.PlayerManager.NeutralPlayer;
        attacker.SelectUnits(new[] { target });
        Assert.True(target.IsSelected);
        Assert.False(target.IsKindOf(ObjectKinds.HasHealthBar));

        // WP1166 cost measurements. Loads and cascades run on buildings other than the captured one.
        var integrity = game.GameLogic.GeneratedBuildingIntegrity;
        var loadFirstMs = new List<double>();
        foreach (var building in buildingObjects.Where(b => b != target).Take(FirstLoadSamples))
        {
            var start = Stopwatch.GetTimestamp();
            ((GeneratedBuildingBody)building.BodyModule).AttemptDamage(ProbeLoad(building, ProbeLoadAmount));
            loadFirstMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        var loadRepeatMs = new double[RepeatLoadSamples];
        var repeatTarget = buildingObjects.FirstOrDefault(b => b != target && ((GeneratedBuildingBody)b.BodyModule).IntegrityState != GeneratedBuildingState.Destroyed);
        for (var i = 0; i < RepeatLoadSamples && repeatTarget is not null; i++)
        {
            var start = Stopwatch.GetTimestamp();
            ((GeneratedBuildingBody)repeatTarget.BodyModule).AttemptDamage(ProbeLoad(repeatTarget, ProbeLoadAmount * 0.01f));
            loadRepeatMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var cascadeTarget = buildingObjects.Where(b => b != target && b.BodyModule is GeneratedBuildingBody { IntegritySectionCount: > 0 })
            .OrderBy(b => ((GeneratedBuildingBody)b.BodyModule).SourceId, StringComparer.Ordinal)
            .FirstOrDefault();
        // Drain the pending work of the loads above so the cascade measurement covers only its own building.
        for (var tick = 0; tick < CascadeTickLimit && integrity.ActiveBuildingCount > 0; tick++)
        {
            integrity.Tick(game.GameLogic.CurrentFrame);
        }

        var cascadeTicksMs = new List<double>();
        var collapses = 0;
        var cascadeLoads = 0;
        var cascadeDestroyed = false;
        if (cascadeTarget is not null)
        {
            var cascadeBody = (GeneratedBuildingBody)cascadeTarget.BodyModule;
            integrity.SectionCollapsed += (_, _) => collapses++;
            integrity.BuildingDestroyed += (_, args) => cascadeDestroyed = ReferenceEquals(args.Building, cascadeTarget);
            // Each load reaches the standing sections nearest the impact, so loads repeat until the building is destroyed.
            while (!cascadeDestroyed && cascadeLoads < CascadeLoadLimit)
            {
                cascadeBody.AttemptDamage(ProbeLoad(cascadeTarget, ProbeCascadeAmount));
                cascadeLoads++;
                for (var tick = 0; tick < CascadeTickLimit && integrity.ActiveBuildingCount > 0; tick++)
                {
                    var start = Stopwatch.GetTimestamp();
                    integrity.Tick(game.GameLogic.CurrentFrame);
                    cascadeTicksMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
        }

        var postDestructionMs = new double[PostDestructionRenders];
        for (var i = 0; i < PostDestructionRenders; i++)
        {
            game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
            var start = Stopwatch.GetTimestamp();
            game.Render();
            postDestructionMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var captureCamera = CameraFor(target, CaptureOffset);
        game.Scene3D.Camera.SetLookAt(captureCamera.Eye, captureCamera.Look, Vector3.UnitZ);
        var camera3D = game.Scene3D.Camera;
        var selectedId = ((GeneratedBuildingBody)target.BodyModule).SourceId;
        var boxCorners = BoxCorners(target);
        var boxRect = ScreenBounds(camera3D, boxCorners);
        var meshRect = ScreenBounds(camera3D, RenderedVertices(package, selectedId));

        // Outline only: the engine's SelectionGui fills its rectangle, so it stays hidden. The fitted box's
        // twelve edges are drawn through the debug overlay, which projects world lines into the frame.
        game.Scene3D.SelectionGui.SelectionBoxVisible = false;
        var overlay = game.Scene3D.DebugOverlay;
        overlay.Enabled = true;
        var outlineColor = new ColorRgbaF(1f, 0.85f, 0f, 1f);
        for (var i = 0; i < boxCorners.Count; i++)
        {
            for (var j = i + 1; j < boxCorners.Count; j++)
            {
                if (BitCount(i ^ j) == 1)
                {
                    overlay.DrawLine(boxCorners[i], boxCorners[j], outlineColor);
                }
            }
        }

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
            damageUpdateSamples = damage.UpdateMs.Length,
            damageUpdateMeanMs = damage.UpdateMs.Length > 0 ? Mean(damage.UpdateMs) : 0d,
            damageUpdateMedianMs = damage.UpdateMs.Length > 0 ? Median(damage.UpdateMs) : 0d,
            renderWithDamageMedianMs = Median(damage.RenderMs),
            renderWithDamageMeanMs = Mean(damage.RenderMs),
            layerVertices = meshSizes.LayerVertices,
            uploadedVertices = meshSizes.UploadedVertices,
            uploadedSegments = meshSizes.Segments,
            uploadedTexCoordBytes = meshSizes.TexCoordBytes,
            segmentUpdateSamples = segmentUpdateMs.Length,
            segmentUpdateMeanMs = segmentUpdateMs.Length > 0 ? Mean(segmentUpdateMs) : 0d,
            segmentUpdateMedianMs = segmentUpdateMs.Length > 0 ? Median(segmentUpdateMs) : 0d,
            renderAfterDestructionMeanMs = Mean(postDestructionMs),
            renderAfterDestructionMedianMs = Median(postDestructionMs),
            structuredBuildings = buildingObjects.Count(b => ((GeneratedBuildingBody)b.BodyModule).IntegritySectionCount > 0),
            loadFirstPerBuildingMeanMs = loadFirstMs.Count > 0 ? Mean(loadFirstMs.ToArray()) : 0d,
            loadFirstSamples = loadFirstMs.Count,
            loadRepeatMeanMs = Mean(loadRepeatMs),
            loadRepeatSamples = RepeatLoadSamples,
            cascadeCollapseEvents = collapses,
            cascadeLoads,
            cascadeDestroyed,
            cascadeTicks = cascadeTicksMs.Count,
            cascadeTotalMs = cascadeTicksMs.Sum(),
            cascadeMeanTickMs = cascadeTicksMs.Count > 0 ? Mean(cascadeTicksMs.ToArray()) : 0d,
            selectedBuildingId = selectedId,
            buildingBase = target.Translation.ToString(),
            buildingBoxHalfExtents = $"{target.Geometry.Shapes[0].MajorRadius:F3} x {target.Geometry.Shapes[0].MinorRadius:F3}",
            buildingBoxHeight = target.Geometry.Shapes[0].Height,
            outline = "fitted box edges, yellow, DebugOverlay lines; SelectionGui fill disabled",
            selectionBoxScreen = $"{boxRect.MinX:F1},{boxRect.MinY:F1} - {boxRect.MaxX:F1},{boxRect.MaxY:F1}",
            renderedMeshScreen = $"{meshRect.MinX:F1},{meshRect.MinY:F1} - {meshRect.MaxX:F1},{meshRect.MaxY:F1}",
            capture = png,
            userRoot,
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    // WP1100 evidence: frames of one Sedan building losing sections and then disappearing. Runs only when WP1100_GIF_FRAMES
    // names a directory that does not exist yet and WP1098_PROBE_PACKAGE names the package. Frames are PNGs named by index;
    // the state file lists each captured frame with its collapsed count.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void DestructionFrames()
    {
        var package = Environment.GetEnvironmentVariable("WP1098_PROBE_PACKAGE")?.Trim();
        var frames = Environment.GetEnvironmentVariable("WP1100_GIF_FRAMES")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(frames))
        {
            return;
        }

        Assert.False(Directory.Exists(frames), $"Refusing to overwrite {frames}.");
        Directory.CreateDirectory(frames);

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1100-gif", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);
        using var game = new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        game.LoadMap(package, [], GameType.SinglePlayer);
        game.EnableFixedLogicTimestep();
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));

        var buildingObjects = game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();
        for (var i = 0; i < WarmTicks; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var target = ChooseVisibleBuilding(game, buildingObjects, CaptureOffset);
        var body = (GeneratedBuildingBody)target.BodyModule;
        var camera = CameraFor(target, CaptureOffset);
        var log = new List<string>();
        var collapsed = CollapsedCount(body);

        void Capture(string label)
        {
            game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
            game.Render();
            var index = log.Count;
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, Path.Combine(frames, $"frame-{index:0000}.png"));
            log.Add($"{index:0000}|{label}|collapsed={CollapsedCount(body)}|destroyed={target.IsDestroyed}");
        }

        Capture("intact");
        Capture("intact");

        for (var tick = 0; tick < GifTickLimit && !target.IsDestroyed; tick++)
        {
            if (!body.HasIntegrityWork)
            {
                body.AttemptDamage(ProbeLoad(target, GifLoadAmount));
            }

            game.Update(Array.Empty<InputMessage>());
            var now = CollapsedCount(body);
            if (now != collapsed || target.IsDestroyed)
            {
                collapsed = now;
                Capture(target.IsDestroyed ? "destroyed" : "collapsed");
            }
        }

        Assert.True(target.IsDestroyed, "The building did not reach destruction within the tick limit.");
        for (var i = 0; i < GifPostDestructionFrames; i++)
        {
            Capture("after-destruction");
        }

        File.WriteAllLines(Path.Combine(frames, "state.txt"), log);
    }

    // WP1161 evidence: the roof section of one Sedan building nearest the camera weakens, reaches near failure, and collapses
    // while the rest of the building stays standing. A roof has no dependents above it, so its collapse does not cascade. Runs only when WP1161_GIF_FRAMES names a directory that does not
    // exist yet and WP1098_PROBE_PACKAGE names the package. Loads are aimed at the section's centroid with a 0.1 m reach.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void DamageFrames()
    {
        var package = Environment.GetEnvironmentVariable("WP1098_PROBE_PACKAGE")?.Trim();
        var frames = Environment.GetEnvironmentVariable("WP1161_GIF_FRAMES")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(frames))
        {
            return;
        }

        Assert.False(Directory.Exists(frames), $"Refusing to overwrite {frames}.");
        Directory.CreateDirectory(frames);

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1161-gif", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);
        using var game = new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        game.LoadMap(package, [], GameType.SinglePlayer);
        game.EnableFixedLogicTimestep();
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));

        var buildingObjects = game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();
        for (var i = 0; i < WarmTicks; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var target = ChooseVisibleBuilding(game, buildingObjects, CaptureOffset);
        var body = (GeneratedBuildingBody)target.BodyModule;
        var camera = CameraFor(target, CaptureOffset);
        var layer = new PackageReader(package).Read().Buildings!;
        var (section, centroid) = RoofNearest(layer, body.SourceId, camera.Eye);

        var log = new List<string>();
        var lastLevel = body.GetSectionDamageLevel(section);
        var lastCollapsed = body.GetSectionState(section) == GeneratedSectionState.Collapsed;

        void Capture(string label)
        {
            game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
            game.Render();
            var index = log.Count;
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, Path.Combine(frames, $"frame-{index:0000}.png"));
            var others = Enumerable.Range(0, body.IntegritySectionCount)
                .Where(s => s != section && (body.GetSectionDamageLevel(s) != GeneratedSectionDamageLevel.Intact || body.GetSectionState(s) == GeneratedSectionState.Collapsed))
                .Select(s => $"{s}:{body.GetSectionId(s)}:{body.GetSectionDamageLevel(s)}:{body.GetSectionState(s)}")
                .ToList();
            log.Add($"{index:0000}|{label}|section={section}|level={body.GetSectionDamageLevel(section)}|collapsed={body.GetSectionState(section) == GeneratedSectionState.Collapsed}|othersNotIntact={string.Join(";", others)}|buildingDestroyed={target.IsDestroyed}");
        }

        Capture("intact");
        Capture("intact");

        for (var tick = 0; tick < GifTickLimit && !lastCollapsed; tick++)
        {
            if (!body.HasIntegrityWork)
            {
                body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = DamageGifLoadAmount, ImpactPosition = centroid, ShockWaveRadius = 0.1f });
            }

            game.Update(Array.Empty<InputMessage>());
            var level = body.GetSectionDamageLevel(section);
            var collapsed = body.GetSectionState(section) == GeneratedSectionState.Collapsed;
            if (level != lastLevel || collapsed != lastCollapsed)
            {
                lastLevel = level;
                lastCollapsed = collapsed;
                Capture(collapsed ? "collapsed" : level.ToString().ToLowerInvariant());
            }
            else if (tick % DamageProgressStride == 0 && !collapsed)
            {
                Capture("progress");
            }
        }

        Assert.True(lastCollapsed, "The section did not collapse within the tick limit.");
        for (var i = 0; i < GifPostDestructionFrames; i++)
        {
            game.Update(Array.Empty<InputMessage>());
            Capture("after-collapse");
        }

        File.WriteAllLines(Path.Combine(frames, "state.txt"), log);
    }

    // Roof section chosen for the damage capture: of the five roof sections nearest the eye, the one with the most triangles.
    // Returns its index in the package and the centre of its integrity box in meters (the cell and storey cube the model uses
    // for reach), so a small-reach load there reaches that section alone.
    private static (int Section, Vector3 Centre) RoofNearest(BuildingLayerSet layer, string identity, Vector3 eye)
    {
        var building = layer.Buildings.Single(b => GeneratedBuildingObjects.IdentityOf(b) == identity);
        var metersPerUnit = UnitConversionPolicy.GeneralsFeetToMeters;
        var cellMeters = building.Structure!.CellSize * metersPerUnit;
        var storeyMeters = building.Structure.StoreyHeight * metersPerUnit;
        var candidates = new List<(int Section, Vector3 Centre, float Distance, int Triangles)>();
        for (var s = 0; s < building.Structure.Sections.Count; s++)
        {
            var section = building.Structure.Sections[s];
            if (section.Kind != BuildingSectionKind.Roof)
            {
                continue;
            }

            var centre = new Vector3(
                (float)((section.CellX + 0.5) * cellMeters),
                (float)((section.CellY + 0.5) * cellMeters),
                (float)((building.BaseZ * metersPerUnit) + ((section.Storey + 0.5) * storeyMeters)));
            candidates.Add((s, centre, Vector3.Distance(eye, centre), section.MeshRanges.Sum(range => range.IndexCount / 3)));
        }

        var chosen = candidates.OrderBy(c => c.Distance).Take(5).OrderByDescending(c => c.Triangles).First();
        return (chosen.Section, chosen.Centre);
    }

    private static int CollapsedCount(GeneratedBuildingBody body) =>
        Enumerable.Range(0, body.IntegritySectionCount).Count(s => body.GetSectionState(s) == GeneratedSectionState.Collapsed);

    // WP1161: times one level write per sampled section, then renders with those sections at NearFailure, then clears.
    private static (double[] UpdateMs, double[] RenderMs) MeasureDamage(Game game, IReadOnlyList<GameObject> buildings, (Vector3 Eye, Vector3 Look) view)
    {
        var renderer = CurrentRenderer(game);
        var sections = buildings
            .SelectMany(b => Enumerable.Range(0, ((GeneratedBuildingBody)b.BodyModule).IntegritySectionCount)
                .Select(s => (Id: ((GeneratedBuildingBody)b.BodyModule).SourceId, Section: s)))
            .Take(DamageUpdateSamples)
            .ToList();

        var updateMs = new double[sections.Count];
        for (var i = 0; i < sections.Count; i++)
        {
            var start = Stopwatch.GetTimestamp();
            renderer.SetSectionDamageLevel(sections[i].Id, sections[i].Section, GeneratedSectionDamageLevel.Weakened);
            updateMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        foreach (var (id, section) in sections)
        {
            renderer.SetSectionDamageLevel(id, section, GeneratedSectionDamageLevel.NearFailure);
        }

        var renderMs = new double[DamageRenders];
        for (var i = 0; i < DamageRenders; i++)
        {
            game.Scene3D.Camera.SetLookAt(view.Eye, view.Look, Vector3.UnitZ);
            var start = Stopwatch.GetTimestamp();
            game.Render();
            renderMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        renderer.ClearDamage();
        return (updateMs, renderMs);
    }

    // Vertices uploaded for generated buildings (after the per-section split) against the layer's vertices.
    private static (int LayerVertices, int UploadedVertices, int Segments, long TexCoordBytes) MeshSizes(Game game, string package)
    {
        var layer = new PackageReader(package).Read().Buildings!;
        var layerVertices = layer.MeshChunks.Sum(c => c.Segments.Sum(seg => seg.Vertices.Count));
        var field = typeof(GeneratedBuildingRenderer).GetField("_segments", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var segments = (System.Collections.IEnumerable)field.GetValue(CurrentRenderer(game))!;
        var count = 0;
        var uploaded = 0;
        long bytes = 0;
        foreach (var segment in segments)
        {
            count++;
            var texCoords = (Array)segment.GetType().GetProperty("TexCoords")!.GetValue(segment)!;
            uploaded += texCoords.Length;
            bytes += (long)texCoords.Length * System.Runtime.InteropServices.Marshal.SizeOf<MeshShaderResources.MeshVertex.TexCoords>();
        }

        return (layerVertices, uploaded, count, bytes);
    }

    // Hides one section per sampled building, timing each index update, then restores every range.
    private static double[] MeasureSegmentUpdates(Game game, IReadOnlyList<GameObject> buildings)
    {
        var renderer = CurrentRenderer(game);
        var sections = buildings
            .SelectMany(b => Enumerable.Range(0, ((GeneratedBuildingBody)b.BodyModule).IntegritySectionCount)
                .Select(s => (Id: ((GeneratedBuildingBody)b.BodyModule).SourceId, Section: s)))
            .Take(SegmentUpdateSamples)
            .ToList();

        var ms = new double[sections.Count];
        for (var i = 0; i < sections.Count; i++)
        {
            var start = Stopwatch.GetTimestamp();
            renderer.HideSection(sections[i].Id, sections[i].Section);
            ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        renderer.ShowAll();
        return ms;
    }

    private static GeneratedBuildingRenderer CurrentRenderer(Game game) =>
        (GeneratedBuildingRenderer)typeof(Game).GetField("_generatedBuildingRenderer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(game)!;

    private static DamageInfoInput ProbeLoad(GameObject building, float amount) => new()
    {
        DamageType = DamageType.Explosion,
        Amount = amount,
        ImpactPosition = building.Translation + new Vector3(0f, 0f, 1.5f),
    };

    // Largest footprint first. A candidate passes when its projected box lies inside the frame, is at least
    // 150 px wide, and no other live object is nearer the camera while overlapping it on screen: other buildings
    // by projected box, other objects (trees, props) by their base point, within 10 px.
    private static GameObject ChooseVisibleBuilding(Game game, IReadOnlyList<GameObject> buildings, Vector3 offset)
    {
        const float FrameWidth = 960f;
        const float FrameHeight = 720f;
        const float Margin = 20f;
        const float MinWidth = 150f;
        const float ClearPixels = 10f;

        var camera = game.Scene3D.Camera;
        var live = game.Scene3D.GameObjects.Objects.Where(o => !o.Hidden).ToList();
        var candidates = buildings
            .OrderByDescending(b => b.Geometry.Shapes[0].MajorRadius * b.Geometry.Shapes[0].MinorRadius)
            .ThenBy(b => ((GeneratedBuildingBody)b.BodyModule).SourceId, StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var view = CameraFor(candidate, offset);
            camera.SetLookAt(view.Eye, view.Look, Vector3.UnitZ);
            var rect = ScreenBounds(camera, BoxCorners(candidate));
            if (rect.MinX < Margin || rect.MinY < Margin || rect.MaxX > FrameWidth - Margin || rect.MaxY > FrameHeight - Margin || rect.MaxX - rect.MinX < MinWidth)
            {
                continue;
            }

            var distance = Vector3.Distance(view.Eye, candidate.Translation);
            var occluded = live.Any(o =>
            {
                if (ReferenceEquals(o, candidate) || Vector3.Distance(view.Eye, o.Translation) >= distance)
                {
                    return false;
                }

                if (o.BodyModule is GeneratedBuildingBody)
                {
                    var other = ScreenBounds(camera, BoxCorners(o));
                    return other.MinX <= rect.MaxX + ClearPixels && other.MaxX >= rect.MinX - ClearPixels
                        && other.MinY <= rect.MaxY + ClearPixels && other.MaxY >= rect.MinY - ClearPixels;
                }

                var p = camera.WorldToScreenPoint(o.Translation);
                return p.X >= rect.MinX - ClearPixels && p.X <= rect.MaxX + ClearPixels
                    && p.Y >= rect.MinY - ClearPixels && p.Y <= rect.MaxY + ClearPixels;
            });
            if (!occluded)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No generated building is in frame and unobstructed from the capture camera.");
    }

    private static int BitCount(int value) => System.Numerics.BitOperations.PopCount((uint)value);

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

    // WP1101 probe: loads a package with baseline masks, destroys one building whose footprint no other source claims,
    // and records the path and passability across its former cells. Runs only when WP1101_PROBE_PACKAGE and WP1101_PROBE_OUT are set.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void FootprintClearingProbe()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_PROBE_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_PROBE_OUT")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var model = new PackageReader(package).Read();
        var target = ChooseIsolatedBuilding(model);

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-probe", Guid.NewGuid().ToString("N"));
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

        var navigation = game.Scene3D.Navigation;
        var terrain = game.Scene3D.Terrain;
        var buildingObject = game.Scene3D.GameObjects.Objects.Single(o => o.BodyModule is GeneratedBuildingBody body && body.SourceId == target.Identity);
        var cells = target.Cells;

        var blockedBefore = cells.Count(c => !navigation.Graph.GetNode(c.X, c.Y).IsPassable);
        var pathBefore = PathThroughCells(navigation, target);

        for (var i = 0; i < WarmTicks; i++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var normalMs = new double[MeasuredTicks];
        for (var i = 0; i < MeasuredTicks; i++)
        {
            var start = Stopwatch.GetTimestamp();
            game.Update(Array.Empty<InputMessage>());
            normalMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var body = (GeneratedBuildingBody)buildingObject.BodyModule;
        var destroyFrameMs = 0d;
        var frames = 0;
        for (; frames < 2000 && !buildingObject.IsDestroyed; frames++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = buildingObject.Translation + new Vector3(0f, 0f, 1f) });
            var start = Stopwatch.GetTimestamp();
            game.Update(Array.Empty<InputMessage>());
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (buildingObject.IsDestroyed)
            {
                destroyFrameMs = elapsed;
            }
        }

        Assert.True(buildingObject.IsDestroyed, "The probe building must reach destruction.");

        var blockedAfter = cells.Count(c => !navigation.Graph.GetNode(c.X, c.Y).IsPassable);
        var impassableAfter = cells.Count(c => terrain.ImpassableAt(NodeWorld(navigation, c)));
        var pathAfter = PathThroughCells(navigation, target);
        var passableAfter = cells.Count(c => navigation.Graph.GetNode(c.X, c.Y).IsPassable);

        var lines = new[]
        {
            $"package={package}",
            $"building={target.Identity} claimedCells={cells.Count}",
            $"loadMs={loadMs:F1}",
            $"blockedNodesBefore={blockedBefore} blockedNodesAfter={blockedAfter} passableAfter={passableAfter}",
            $"terrainImpassableAfter={impassableAfter}",
            $"pathCellsBefore={pathBefore} pathCellsAfter={pathAfter}",
            $"destroyFrames={frames} normalFrameMedianMs={Median(normalMs):F3} destroyFrameMs={destroyFrameMs:F3}",
        };
        File.WriteAllLines(output, lines);
    }

    private sealed record ProbeBuilding(string Identity, IReadOnlyList<(int X, int Y)> Cells, Vector3 Centre);

    // A building whose claimed cells no other building claims and whose baseline is clear, so its release must open them.
    private static ProbeBuilding ChooseIsolatedBuilding(MapInterchange model, IReadOnlySet<(int X, int Y)>? avoid = null, Func<IReadOnlyList<(int X, int Y)>, bool>? accept = null)
    {
        var chunks = model.Layout.Chunks.ToDictionary(c => (c.Key.Cx, c.Key.Cy));
        var width = model.Layout.LatticeWidth;
        var claimCount = new Dictionary<(int X, int Y), int>();
        foreach (var building in model.Buildings!.Buildings)
        {
            foreach (var cell in building.ClaimedCells!)
            {
                claimCount[(cell.X, cell.Y)] = claimCount.GetValueOrDefault((cell.X, cell.Y)) + 1;
            }
        }

        foreach (var building in model.Buildings!.Buildings)
        {
            var cells = building.ClaimedCells!.Select(c => (c.X, c.Y)).ToArray();
            if (cells.Length < 9 || cells.Any(c => claimCount[c] != 1 || BaselineBits(chunks, c) != 0 || avoid?.Contains(c) == true) || accept?.Invoke(cells) == false)
            {
                continue;
            }

            return new ProbeBuilding($"{building.SourceId}/{building.FeatureId}", cells, Vector3.Zero);
        }

        throw new InvalidOperationException($"No isolated building in a {width}-wide lattice.");
    }

    private static int BaselineBits(IReadOnlyDictionary<(int Cx, int Cy), Chunk> chunks, (int X, int Y) cell)
    {
        var cx = Math.Min(cell.X / MapChunkGeometry.IntervalsPerChunkAxis, 2);
        var cy = Math.Min(cell.Y / MapChunkGeometry.IntervalsPerChunkAxis, 2);
        var chunk = chunks[(cx, cy)];
        var i = cell.X - (cx * MapChunkGeometry.IntervalsPerChunkAxis);
        var j = cell.Y - (cy * MapChunkGeometry.IntervalsPerChunkAxis);
        return chunk.BaselineMasks!.Flags[(j * MapChunkGeometry.CorePointsPerAxis) + i];
    }

    private static Vector3 NodeWorld(Panopticon.Navigation.Navigation navigation, (int X, int Y) cell)
    {
        var position = navigation.GetNodePosition(navigation.Graph.GetNode(cell.X, cell.Y));
        return new Vector3(position.X, position.Y, 0f);
    }

    // Plans across the footprint's middle row and counts sampled path points that fall on its claimed cells.
    private static int PathThroughCells(Panopticon.Navigation.Navigation navigation, ProbeBuilding target)
    {
        var minX = target.Cells.Min(c => c.X);
        var maxX = target.Cells.Max(c => c.X);
        var midY = (int)Math.Round(target.Cells.Average(c => c.Y));
        var start = NodeWorld(navigation, (minX - 4, midY));
        var end = NodeWorld(navigation, (maxX + 4, midY));
        var path = navigation.CalculatePath(start, end, out _);
        var claimed = new HashSet<(int X, int Y)>(target.Cells);
        var hits = 0;
        for (var i = 0; i + 1 < path.Count; i++)
        {
            for (var t = 0; t <= 8; t++)
            {
                var p = Vector3.Lerp(path[i], path[i + 1], t / 8f);
                var node = navigation.GetNodeAt(p);
                if (node is not null && claimed.Contains((node.X, node.Y)))
                {
                    hits++;
                }
            }
        }

        return hits;
    }

    // WP1101 save/load probe: destroys one building, saves, restores into a fresh game, and checks the whole runtime state
    // (passability grid, terrain feed, unbuildable bits) against the pre-save state. A second building is destroyed after the
    // restore, and an independent fresh run must end in the same state. Runs only when WP1101_SAVE_PACKAGE and WP1101_SAVE_OUT are set.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void FootprintSaveLoadProbe()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_SAVE_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_SAVE_OUT")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var model = new PackageReader(package).Read();
        var first = ChooseIsolatedBuilding(model);
        var second = ChooseIsolatedBuilding(model, new HashSet<(int X, int Y)>(first.Cells));
        var allCells = first.Cells.Concat(second.Cells).Distinct().OrderBy(c => c.Y).ThenBy(c => c.X).ToArray();

        var log = new List<string> { $"first={first.Identity} second={second.Identity} claimed={allCells.Length}" };

        using var game = NewProbeGame();
        StartProbeGame(game, package);
        DestroyBuilding(game, FindBuilding(game, first.Identity));
        var beforeSave = StateHash(game, allCells);
        var saved = SaveGame(game);
        log.Add($"saveBytes={saved.Length} stateBeforeSave={beforeSave}");

        using var restored = NewProbeGame();
        StartProbeGame(restored, package);
        LoadGame(restored, saved);
        var afterRestore = StateHash(restored, allCells);
        log.Add($"stateAfterRestore={afterRestore} firstObjectPresent={FindBuilding(restored, first.Identity) is not null}");
        var diffs = CompareComponents(game, restored, allCells);
        log.Add($"componentDiffs={diffs}");
        File.WriteAllLines(output + ".partial", log);
        Assert.Equal(beforeSave, afterRestore);
        Assert.Null(FindBuilding(restored, first.Identity));

        DestroyBuilding(restored, FindBuilding(restored, second.Identity));
        var afterSecond = StateHash(restored, allCells);
        var secondCleared = second.Cells.All(c => restored.Scene3D.Navigation.Graph.GetNode(c.X, c.Y).IsPassable && !restored.GeneratedBuildingFootprintState.IsUnbuildable(c.X, c.Y));
        log.Add($"stateAfterSecondDestroy={afterSecond} secondCellsCleared={secondCleared}");
        Assert.True(secondCleared);

        using var fresh = NewProbeGame();
        StartProbeGame(fresh, package);
        DestroyBuilding(fresh, FindBuilding(fresh, first.Identity));
        DestroyBuilding(fresh, FindBuilding(fresh, second.Identity));
        var independent = StateHash(fresh, allCells);
        log.Add($"independentRunState={independent} deterministic={independent == afterSecond}");
        Assert.Equal(afterSecond, independent);

        File.WriteAllLines(output, log);
    }

    // Loads the map and records its path as the live map, which the save path requires.
    private static void StartProbeGame(Panopticon.Game game, string package)
    {
        game.LoadMap(package, [], GameType.SinglePlayer);
        game.RecordLiveMapForTest(package, GameType.SinglePlayer);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.EnableFixedLogicTimestep();
    }

    private static Panopticon.Game NewProbeGame()
    {
        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-save", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);
        return new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);
    }

    private static GameObject FindBuilding(Panopticon.Game game, string identity) =>
        game.Scene3D.GameObjects.Objects.SingleOrDefault(o => !o.IsDestroyed && o.BodyModule is GeneratedBuildingBody body && body.SourceId == identity);

    private static void DestroyBuilding(Panopticon.Game game, GameObject building)
    {
        Assert.NotNull(building);
        var body = (GeneratedBuildingBody)building.BodyModule;
        for (var frame = 0; frame < 2000 && !building.IsDestroyed; frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = building.Translation + new Vector3(0f, 0f, 1f) });
            game.Update(Array.Empty<InputMessage>());
        }

        Assert.True(building.IsDestroyed);
    }

    private static byte[] SaveGame(Panopticon.Game game)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            // The map chunk embeds a map archive entry, which a package directory does not have; the restore loads the package already.
            SaveFile.Persist(writer, name => SaveFile.IsLogicChunk(name) && name != "CHUNK_GameStateMap");
        }

        return stream.ToArray();
    }

    private static void LoadGame(Panopticon.Game game, byte[] bytes)
    {
        var directory = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-save", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "wp1101.sav");
        File.WriteAllBytes(path, bytes);
        game.LoadSaveFile(new FileSystemEntry(new DiskFileSystem(directory), path, (uint)bytes.Length, () => File.OpenRead(path)));
    }

    // Per-component mismatch counts between two games over the full grid and the claimed cells.
    private static string CompareComponents(Panopticon.Game a, Panopticon.Game b, (int X, int Y)[] claimed)
    {
        var nav = 0;
        var feed = 0;
        for (var y = 0; y < a.Scene3D.Navigation.GridHeight; y++)
        {
            for (var x = 0; x < a.Scene3D.Navigation.GridWidth; x++)
            {
                if (a.Scene3D.Navigation.Graph.GetNode(x, y).IsPassable != b.Scene3D.Navigation.Graph.GetNode(x, y).IsPassable)
                {
                    nav++;
                }

                if (a.Scene3D.Terrain.ImpassabilityOverride[x, y] != b.Scene3D.Terrain.ImpassabilityOverride[x, y])
                {
                    feed++;
                }
            }
        }

        var unbuildable = claimed.Count(c => a.GeneratedBuildingFootprintState.IsUnbuildable(c.X, c.Y) != b.GeneratedBuildingFootprintState.IsUnbuildable(c.X, c.Y));
        return $"nav={nav} feed={feed} unbuildable={unbuildable}";
    }

    // Hash over the footprint-controlled state: the full terrain impassability feed, passability of the claimed cells, and
    // the unbuildable bits of the claimed cells. Passability off the footprints is driven by object colliders, which a restore
    // does not replay, so it is reported by CompareComponents and not hashed.
    private static string StateHash(Panopticon.Game game, (int X, int Y)[] claimed)
    {
        var navigation = game.Scene3D.Navigation;
        var feed = game.Scene3D.Terrain.ImpassabilityOverride;
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var row = new byte[navigation.GridWidth];
        for (var y = 0; y < navigation.GridHeight; y++)
        {
            for (var x = 0; x < navigation.GridWidth; x++)
            {
                row[x] = (byte)(feed[x, y] ? 1 : 0);
            }

            sha.AppendData(row);
        }

        foreach (var (x, y) in claimed)
        {
            sha.AppendData([(byte)(navigation.Graph.GetNode(x, y).IsPassable ? 1 : 0), (byte)(game.GeneratedBuildingFootprintState.IsUnbuildable(x, y) ? 1 : 0)]);
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    // WP1101 evidence probe: orders one unit across an isolated footprint while it stands and again after it is destroyed,
    // captures the same camera at the same approach point each time, and records the unit's trajectory. The navigation
    // debug overlay (impassable nodes in red) is switched on for these frames only. Runs only when WP1101_EVIDENCE_PACKAGE,
    // WP1101_EVIDENCE_OUT (log file), and WP1101_EVIDENCE_PNG_PREFIX (PNG path prefix; "-before.png" and "-after.png" are appended)
    // are set.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void FootprintRouteEvidenceProbe()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_EVIDENCE_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_EVIDENCE_OUT")?.Trim();
        var pngPrefix = Environment.GetEnvironmentVariable("WP1101_EVIDENCE_PNG_PREFIX")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(pngPrefix))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");
        Assert.False(File.Exists(pngPrefix + "-before.png"), "Refusing to overwrite the before image.");
        Assert.False(File.Exists(pngPrefix + "-after.png"), "Refusing to overwrite the after image.");

        var model = new PackageReader(package).Read();
        var width = model.Layout.LatticeWidth;
        var target = ChooseIsolatedBuilding(model, accept: cells => cells.Min(c => c.X) >= 40 && cells.Max(c => c.X) <= width - 41);
        var log = new List<string> { $"building={target.Identity} claimed={target.Cells.Count}" };

        using var game = NewProbeGame();
        StartProbeGame(game, package);
        game.Scene3D.DebugOverlay.Enabled = true;
        game.Scene3D.DebugOverlay.ShowColliders = true;
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));

        var navigation = game.Scene3D.Navigation;
        var building = FindBuilding(game, target.Identity);
        var minX = target.Cells.Min(c => c.X);
        var maxX = target.Cells.Max(c => c.X);
        var midY = (int)Math.Round(target.Cells.Average(c => c.Y));
        var from = NodeWorld(navigation, (minX - 20, midY));
        var targetCell = Enumerable.Range(maxX + 20, 20).Select(x => (x, midY)).First(c => navigation.Graph.GetNode(c.Item1, c.Item2).IsPassable);
        var to = NodeWorld(navigation, targetCell);
        var centre = building.Translation;
        var player = game.Scene3D.LocalPlayer;
        var camera = (Eye: centre + new Vector3(-90f, -110f, 150f), Look: centre + new Vector3(0f, 0f, 10f));

        var before = RunRoute(game, player, from, to, centre, camera, pngPrefix + "-before.png");
        log.Add($"before: frames={before.Frames} reached={before.Reached} minDistanceToCentre={before.MinDistance:F1} crossesFootprint={before.CrossesCells(target.Cells)} captureFrame={before.CaptureFrame}");

        DestroyBuilding(game, building);
        var after = RunRoute(game, player, from, to, centre, camera, pngPrefix + "-after.png");
        log.Add($"after: frames={after.Frames} reached={after.Reached} minDistanceToCentre={after.MinDistance:F1} crossesFootprint={after.CrossesCells(target.Cells)} captureFrame={after.CaptureFrame}");

        Assert.False(before.CrossesCells(target.Cells));
        Assert.True(after.CrossesCells(target.Cells));
        File.WriteAllLines(output, log);
    }

    private sealed class RouteRun
    {
        public int Frames { get; set; }

        public bool Reached { get; set; }

        public float MinDistance { get; set; } = float.MaxValue;

        public int CaptureFrame { get; set; } = -1;

        public List<Vector3> Trajectory { get; } = new();

        public bool CrossesCells(IReadOnlyList<(int X, int Y)> cells)
        {
            var set = new HashSet<(int X, int Y)>(cells);
            return Trajectory.Any(p => set.Contains(((int)Math.Round(p.X / Panopticon.Terrain.HeightMap.HorizontalScale), (int)Math.Round(p.Y / Panopticon.Terrain.HeightMap.HorizontalScale))));
        }
    }

    // Plans the route with the navigation planner and drives a unit along it one step per frame. The engine's move order
    // is not used: the unit's movement module did not advance in the probe (see the report). Captures one frame when the unit
    // first comes within 30 meters of the footprint centre.
    private static RouteRun RunRoute(Panopticon.Game game, Player player, Vector3 from, Vector3 to, Vector3 centre, (Vector3 Eye, Vector3 Look) camera, string png)
    {
        var definition = game.AssetStore.ObjectDefinitions.GetByName("AmericaTankCrusader")
            ?? throw new InvalidOperationException("The probe unit definition is missing from the installation.");
        var unit = game.GameLogic.CreateObject(definition, player);
        var route = game.Scene3D.Navigation.CalculatePath(from, to, out _);
        var samples = SampleRoute(route, 1.5f);

        var run = new RouteRun();
        var captured = false;
        foreach (var point in samples)
        {
            unit.UpdateTransform(point, Quaternion.Identity);
            game.Update(Array.Empty<InputMessage>());
            run.Frames++;
            run.Trajectory.Add(point);
            var distance = Vector2.Distance(point.Vector2XY(), centre.Vector2XY());
            run.MinDistance = Math.Min(run.MinDistance, distance);

            if (!captured && distance < 30f)
            {
                captured = true;
                run.CaptureFrame = run.Frames - 1;
                SaveFrame(game, camera, png, samples, point);
            }
        }

        run.Reached = Vector2.Distance(samples[^1].Vector2XY(), to.Vector2XY()) < 5f;
        if (!captured)
        {
            throw new InvalidOperationException($"The route never approached the footprint: waypoints={route.Count} samples={samples.Count} minDistance={run.MinDistance}");
        }

        unit.Destroy();
        return run;
    }

    // Points every step metres apart along the polyline, ending at its last waypoint.
    private static List<Vector3> SampleRoute(IList<Vector3> route, float step)
    {
        var samples = new List<Vector3>();
        for (var i = 0; i + 1 < route.Count; i++)
        {
            var a = route[i];
            var b = route[i + 1];
            var length = Vector2.Distance(a.Vector2XY(), b.Vector2XY());
            var parts = Math.Max(1, (int)Math.Ceiling(length / step));
            for (var k = 0; k < parts; k++)
            {
                samples.Add(Vector3.Lerp(a, b, k / (float)parts));
            }
        }

        samples.Add(route[^1]);
        return samples;
    }

    private static void PaintSquare(SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image, int x, int y, int radius, SixLabors.ImageSharp.PixelFormats.Rgba32 colour)
    {
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                var px = x + dx;
                var py = y + dy;
                if (px >= 0 && py >= 0 && px < image.Width && py < image.Height)
                {
                    image[px, py] = colour;
                }
            }
        }
    }

    // Writes the frame, then the same frame with the planned route (every sample) and the unit's position drawn over it.
    private static void SaveFrame(Panopticon.Game game, (Vector3 Eye, Vector3 Look) camera, string png, IReadOnlyList<Vector3> route, Vector3 unit)
    {
        game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
        game.Render();
        var raw = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-evidence", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, raw);

        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw);
        var cyan = new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 255, 255, 255);
        var magenta = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 255, 255);
        for (var i = 0; i + 1 < route.Count; i++)
        {
            var a = game.Scene3D.Camera.WorldToScreenPoint(route[i]);
            var b = game.Scene3D.Camera.WorldToScreenPoint(route[i + 1]);
            var steps = (int)Math.Ceiling(Vector2.Distance(a.Vector2XY(), b.Vector2XY())) + 1;
            for (var k = 0; k <= steps; k++)
            {
                var p = Vector3.Lerp(a, b, k / (float)steps);
                PaintSquare(image, (int)p.X, (int)p.Y, 2, cyan);
            }
        }

        var unitScreen = game.Scene3D.Camera.WorldToScreenPoint(unit);
        PaintSquare(image, (int)unitScreen.X, (int)unitScreen.Y, 6, magenta);
        using (var output = File.Create(png))
        {
            image.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        File.Delete(raw);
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
