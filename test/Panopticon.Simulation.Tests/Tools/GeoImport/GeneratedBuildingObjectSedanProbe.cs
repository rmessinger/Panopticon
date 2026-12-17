using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Panopticon.Client;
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

    // WP1162 captures view the building from its +X exit side, so an exit on that side is not hidden by the building.
    private static readonly Vector3 ExitSideCaptureOffset = new(45f, -60f, 40f);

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
    private static GameObject ChooseVisibleBuilding(Game game, IReadOnlyList<GameObject> buildings, Vector3 offset, Func<Camera, GameObject, bool>? extraCheck = null)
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

            if (extraCheck is not null && !extraCheck(camera, candidate))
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

    private static bool IsInsideBounds(Vector3 screen, (float MinX, float MinY, float MaxX, float MaxY) bounds) =>
        screen.X >= bounds.MinX && screen.X <= bounds.MaxX && screen.Y >= bounds.MinY && screen.Y <= bounds.MaxY;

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

    // WP1162: one generated building on the Sedan package, garrisonable, timed by GameLogic.Update (one logic frame per call)
    // before and after an infantry occupant enters. Captures the building before entry (a), after entry (b), and after exit (c).
    // Runs only when WP1162_PROBE_PACKAGE and WP1162_PROBE_OUT are set; WP1162_PROBE_PNG_PREFIX names the captures
    // ("a.png", "b.png", "c.png" are appended) and is optional. WP1162_PROBE_LABEL=1 enables the debug overlay and draws
    // the building owner under it in each capture; the overlay is off otherwise.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void Wp1162GarrisonProbe()
    {
        var package = Environment.GetEnvironmentVariable("WP1162_PROBE_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1162_PROBE_OUT")?.Trim();
        var pngPrefix = Environment.GetEnvironmentVariable("WP1162_PROBE_PNG_PREFIX")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "wp1162-probe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);
        using var game = new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);
        game.LoadMap(package, [], GameType.SinglePlayer);
        game.StartRun();
        game.EnableFixedLogicTimestep();
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));

        var buildings = game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();
        var garrisonable = buildings.Where(b => b.FindBehavior<GeneratedBuildingGarrisonContain>()?.TotalSlots > 0).ToList();
        var labelFrames = Environment.GetEnvironmentVariable("WP1162_PROBE_LABEL")?.Trim() == "1";
        if (labelFrames)
        {
            game.Scene3D.DebugOverlay.Enabled = true;
        }

        // The occupant's spawn and exit points must project outside every other building, or the building in front hides them.
        bool ClearOfOtherBuildings(Camera view, GameObject candidate, Vector3 point)
        {
            var screen = view.WorldToScreenPoint(point);
            return !buildings.Any(other => other != candidate && IsInsideBounds(screen, ScreenBounds(view, BoxCorners(other))));
        }

        var target = ChooseVisibleBuilding(game, buildings, ExitSideCaptureOffset, (view, candidate) =>
        {
            var shape = candidate.Geometry.Shapes[0];
            var rotation = candidate.Transform.Rotation;
            var spawn = candidate.Translation + Vector3.Transform(new Vector3(shape.MajorRadius + 4f, 0f, 0f), rotation);
            var exit = candidate.Translation + Vector3.Transform(new Vector3(shape.MajorRadius + 1.5f, 0f, 0f), rotation);
            return ClearOfOtherBuildings(view, candidate, spawn) && ClearOfOtherBuildings(view, candidate, exit);
        });
        var garrison = target.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        Assert.True(garrison.TotalSlots > 0, "The chosen building is not garrisonable.");
        var neutral = game.PlayerManager.NeutralPlayer;
        var civilian = game.PlayerManager.GetCivilianPlayer();
        var owner = game.PlayerManager.Players.FirstOrDefault(p => p != neutral && p != civilian)
            ?? throw new InvalidOperationException("Sedan package has no playable player for the occupant.");
        var shape = target.Geometry.Shapes[0];
        var outside = target.Translation + Vector3.Transform(new Vector3(shape.MajorRadius + 4f, 0f, 0f), target.Transform.Rotation);
        var definition = game.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger")
            ?? throw new InvalidOperationException("AmericaInfantryRanger not found.");
        var unit = game.Scene3D.GameObjects.CreateObject(definition, owner);
        unit.UpdateTransform(outside, null);
        var camera = CameraFor(target, ExitSideCaptureOffset);
        neutral.SelectUnits(new[] { target });

        string PlayerLabel(Player p) => p == owner ? "occupant side" : p == civilian ? "civilian" : p == neutral ? "neutral" : "other";
        var ownerLog = new List<string>();

        string OwnerText() => target.Owner == owner
            ? $"Building owner: occupant side ({owner.Name ?? "unnamed"})"
            : target.Owner == civilian ? "Building owner: civilian" : $"Building owner: {target.Owner.Name ?? "other"}";

        void Frame(string tag)
        {
            if (labelFrames)
            {
                game.Scene3D.DebugOverlay.Label = OwnerText();
            }

            for (var i = 0; i < 3; i++)
            {
                game.Scene3D.Camera.SetLookAt(camera.Eye, camera.Look, Vector3.UnitZ);
                game.Render();
            }

            if (!string.IsNullOrWhiteSpace(pngPrefix))
            {
                var path = pngPrefix + tag + ".png";
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                Assert.False(File.Exists(path), $"Refusing to overwrite {path}.");
                FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, path);
            }

            var ground = game.GameEngine.Terrain.HeightMap.GetHeight(unit.Translation.X, unit.Translation.Y);
            var client = unit.Client;
            var screen = game.Scene3D.Camera.WorldToScreenPoint(unit.Translation);
            ownerLog.Add($"{tag}: unitScreen = ({screen.X:F1},{screen.Y:F1})");
            ownerLog.Add($"{tag}: frame {game.GameLogic.CurrentFrame.Value}, building owner = {PlayerLabel(target.Owner)}, occupants = {garrison.ContainedObjectIds.Count}, unit inside = {unit.ContainerId.IsValid}, containedBy = {unit.ContainedBy is not null}, hidden = {unit.Hidden}, selectable = {unit.IsSelectable}, masked = {unit.TestStatus(ObjectStatus.Masked)}, insideGarrison = {unit.TestStatus(ObjectStatus.InsideGarrison)}, held = {unit.IsDisabledByType(DisabledType.Held)}, destroyed = {unit.IsDestroyed}, translation = {unit.Translation}, terrainZ = {ground:F3}, client = {client?.GetType().Name ?? "null"}, clientVisible = {(client as Drawable)?.IsVisible}, renderable = {(client as Drawable)?.HasRenderableModelForShadowDecal}");
        }

        double[] TimeTicks()
        {
            var ms = new double[MeasuredTicks];
            for (var i = 0; i < MeasuredTicks; i++)
            {
                var start = Stopwatch.GetTimestamp();
                game.GameLogic.Update();
                ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }

            return ms;
        }

        for (var i = 0; i < WarmTicks; i++)
        {
            game.GameLogic.Update();
        }

        Frame("a");
        var emptyTicks = TimeTicks();

        garrison.Add(unit, initial: true);
        for (var i = 0; i < WarmTicks; i++)
        {
            game.GameLogic.Update();
        }

        Frame("b");
        var occupiedTicks = TimeTicks();

        garrison.Evacuate();
        for (var i = 0; i < WarmTicks; i++)
        {
            game.GameLogic.Update();
        }

        Frame("c");

        var report = new
        {
            buildingObjects = buildings.Count,
            garrisonableBuildings = garrisonable.Count,
            targetCapacity = garrison.TotalSlots,
            targetFootprintMajorMinor = $"{shape.MajorRadius:F3} x {shape.MinorRadius:F3}",
            occupantSide = PlayerLabel(owner),
            logicTickEmptyMedianMs = Median(emptyTicks),
            logicTickEmptyMeanMs = Mean(emptyTicks),
            logicTickOccupiedMedianMs = Median(occupiedTicks),
            logicTickOccupiedMeanMs = Mean(occupiedTicks),
            ownerLog,
            captures = string.IsNullOrWhiteSpace(pngPrefix) ? Array.Empty<string>() : new[] { pngPrefix + "a.png", pngPrefix + "b.png", pngPrefix + "c.png" },
            userRoot,
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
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

    private const float OverheadHeightMetres = 170f;

    private const int MaxRouteFrames = 3000;

    private const int StalledFrames = 300;

    // WP1101 evidence probe: orders one unit to the far side of an isolated footprint while it stands and again after it is destroyed.
    // The unit is selected and MoveTo goes through OrderProcessor, so the engine plans and drives the movement. The probe records the
    // unit's own trajectory and renders, from above, the planned route, the trajectory, the claimed cells, and the visible outline.
    // Runs only when WP1101_EVIDENCE_PACKAGE, WP1101_EVIDENCE_OUT (log file), and WP1101_EVIDENCE_PNG_PREFIX (PNG path prefix;
    // "-before.png" and "-after.png" are appended) are set.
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

        using var game = NewProbeGame();
        StartProbeGame(game, package);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));

        var navigation = game.Scene3D.Navigation;
        var building = FindBuilding(game, target.Identity);
        var (from, to) = RouteEndpoints(navigation, target);
        var centre = building.Translation;
        var scene = new EvidenceScene(target, FootprintOutlinesMetres(model, target.Identity), from, to, centre + new Vector3(0f, 0f, OverheadHeightMetres), centre);

        var before = RunOrder(game, scene, pngPrefix + "-before.png");
        DestroyBuilding(game, building);
        var after = RunOrder(game, scene, pngPrefix + "-after.png");

        File.WriteAllLines(output, new[]
        {
            $"building={target.Identity} claimed={target.Cells.Count}",
            $"before: {before.Summary()}",
            $"after: {after.Summary()}",
        });
        Assert.True(before.Reached && after.Reached, "The engine move order must reach the destination in both runs.");
        Assert.False(before.CrossesFootprint);
        Assert.True(after.CrossesFootprint);
    }

    // WP1101 route diagnostic: for one isolated building, logs each claimed cell's nav and footprint state, then the raw A* route,
    // the smoothed route with each segment's line check, and a continuous sample every 0.25 m against the claimed cells and the
    // visible outline, before and after destruction. Runs only when WP1101_DIAG_PACKAGE and WP1101_DIAG_OUT are set.
    [Trait("Category", "Interactive")]
    [GameFact(SageGame.CncGenerals)]
    public void FootprintRouteDiagnosticProbe()
    {
        var package = Environment.GetEnvironmentVariable("WP1101_DIAG_PACKAGE")?.Trim();
        var output = Environment.GetEnvironmentVariable("WP1101_DIAG_OUT")?.Trim();
        if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        Assert.False(File.Exists(output), $"Refusing to overwrite {output}.");

        var model = new PackageReader(package).Read();
        var width = model.Layout.LatticeWidth;
        var target = ChooseIsolatedBuilding(model, accept: cells => cells.Min(c => c.X) >= 40 && cells.Max(c => c.X) <= width - 41);
        var outlines = FootprintOutlinesMetres(model, target.Identity);

        using var game = NewProbeGame();
        StartProbeGame(game, package);
        var navigation = game.Scene3D.Navigation;
        var (from, to) = RouteEndpoints(navigation, target);
        var log = new List<string>
        {
            $"building={target.Identity} claimed={target.Cells.Count} from=({from.X:F2},{from.Y:F2}) to=({to.X:F2},{to.Y:F2}) metresPerCell={Panopticon.Terrain.HeightMap.HorizontalScale:F4}",
        };

        LogClaims(log, game, target);
        LogOverlap(log, "before", game, outlines);
        LogRoutes(log, "before", game, from, to, target, outlines);
        DestroyBuilding(game, FindBuilding(game, target.Identity));
        LogClaims(log, game, target);
        LogOverlap(log, "after", game, outlines);
        LogRoutes(log, "after", game, from, to, target, outlines);
        File.WriteAllLines(output, log);
    }

    // The evidence route: from 20 cells west of the footprint to the first passable cell 20 to 39 cells east, on its middle row.
    private static (Vector3 From, Vector3 To) RouteEndpoints(Panopticon.Navigation.Navigation navigation, ProbeBuilding target)
    {
        var minX = target.Cells.Min(c => c.X);
        var maxX = target.Cells.Max(c => c.X);
        var midY = (int)Math.Round(target.Cells.Average(c => c.Y));
        var from = NodeWorld(navigation, (minX - 20, midY));
        var targetCell = Enumerable.Range(maxX + 20, 20).Select(x => (x, midY)).First(c => navigation.Graph.GetNode(c.Item1, c.Item2).IsPassable);
        return (from, NodeWorld(navigation, targetCell));
    }

    // Visible outline of the building's outer rings in world metres. Package footprints are in game units, one lattice cell per 10.
    private static List<Vector2[]> FootprintOutlinesMetres(MapInterchange model, string identity)
    {
        var metresPerGameUnit = Panopticon.Terrain.HeightMap.HorizontalScale / 10f;
        var building = model.Buildings!.Buildings.Single(b => $"{b.SourceId}/{b.FeatureId}" == identity);
        return building.Parts
            .Select(part => part.Footprint is VectorPolygonGeometry polygon
                ? polygon
                : throw new InvalidDataException($"Building '{identity}' has a non-polygon footprint."))
            .Select(polygon => polygon.OuterRing.Positions
                .Select(p => new Vector2((float)p.X * metresPerGameUnit, (float)p.Y * metresPerGameUnit))
                .ToArray())
            .ToList();
    }

    private static void LogClaims(List<string> log, Panopticon.Game game, ProbeBuilding target)
    {
        var navigation = game.Scene3D.Navigation;
        var feed = game.Scene3D.Terrain.ImpassabilityOverride;
        var footprint = game.GeneratedBuildingFootprintState;
        log.Add($"claims buildingLive={footprint.IsLive(target.Identity)}");
        foreach (var (x, y) in target.Cells.OrderBy(c => c.Y).ThenBy(c => c.X))
        {
            var world = NodeWorld(navigation, (x, y));
            log.Add($"claim ({x},{y}) world=({world.X:F2},{world.Y:F2}) navPassable={navigation.Graph.GetNode(x, y).IsPassable} feedImpassable={feed[x, y]} footprintImpassable={footprint.IsImpassable(x, y)} footprintUnbuildable={footprint.IsUnbuildable(x, y)}");
        }
    }

    // Lattice cells [x, x + 1) x [y, y + 1) in node units, the cells the navigation lookup maps a point to, that overlap the
    // visible outline. Inside is the number of 0.25 m sub-samples of the cell that fall inside the outline, out of 144.
    private static List<(int X, int Y, int Inside)> FootprintOverlapCells(Panopticon.Game game, IReadOnlyList<Vector2[]> outlines)
    {
        var navigation = game.Scene3D.Navigation;
        var step = Panopticon.Terrain.HeightMap.HorizontalScale;
        var points = outlines.SelectMany(o => o).ToArray();
        var cells = new List<(int X, int Y, int Inside)>();
        for (var y = (int)Math.Floor(points.Min(p => p.Y) / step); y <= (int)Math.Floor(points.Max(p => p.Y) / step); y++)
        {
            for (var x = (int)Math.Floor(points.Min(p => p.X) / step); x <= (int)Math.Floor(points.Max(p => p.X) / step); x++)
            {
                if (x < 0 || y < 0 || x >= navigation.GridWidth || y >= navigation.GridHeight)
                {
                    continue;
                }

                var inside = 0;
                for (var i = 0; i < 12; i++)
                {
                    for (var j = 0; j < 12; j++)
                    {
                        var point = new Vector2((x + ((i + 0.5f) / 12f)) * step, (y + ((j + 0.5f) / 12f)) * step);
                        if (outlines.Any(o => InsideRing(o, point)))
                        {
                            inside++;
                        }
                    }
                }

                if (inside > 0)
                {
                    cells.Add((x, y, inside));
                }
            }
        }

        return cells;
    }

    private static void LogOverlap(List<string> log, string label, Panopticon.Game game, IReadOnlyList<Vector2[]> outlines)
    {
        var navigation = game.Scene3D.Navigation;
        var overlapping = FootprintOverlapCells(game, outlines);
        var passable = overlapping
            .Where(c => navigation.Graph.GetNode(c.X, c.Y).IsPassable)
            .Select(c => $"({c.X},{c.Y})overlap={c.Inside / 144f:F2}");
        log.Add($"{label} footprintCells overlapping={overlapping.Count} passable={overlapping.Count(c => navigation.Graph.GetNode(c.X, c.Y).IsPassable)}: {string.Join(" ", passable)}");
    }

    private static void LogRoutes(List<string> log, string label, Panopticon.Game game, Vector3 from, Vector3 to, ProbeBuilding target, IReadOnlyList<Vector2[]> outlines)
    {
        var navigation = game.Scene3D.Navigation;
        var graph = navigation.Graph;
        var claimed = new HashSet<(int X, int Y)>(target.Cells);

        string Describe((int X, int Y) c)
        {
            var tag = claimed.Contains(c) ? "claimed" : graph.GetNode(c.X, c.Y).IsPassable ? "free" : "blocked";
            return $"({c.X},{c.Y}){tag}";
        }

        var rawNodes = navigation.Graph.Search(navigation.GetNodeAt(from), navigation.GetNodeAt(to));
        if (rawNodes is null)
        {
            log.Add($"{label} raw search found no route");
            return;
        }

        var raw = rawNodes.Select(n => (n.X, n.Y)).ToList();
        log.Add($"{label} raw cells={raw.Count} claimed={raw.Count(claimed.Contains)} blocked={raw.Count(c => !graph.GetNode(c.X, c.Y).IsPassable)}");
        log.Add($"{label} raw route: {string.Join(" ", raw.Select(Describe))}");

        var smooth = navigation.CalculatePath(from, to, out _);
        var waypoints = smooth.Select(p => navigation.GetNodeAt(p)).Select(n => (n.X, n.Y)).ToList();
        log.Add($"{label} smoothed waypoints={waypoints.Count}: {string.Join(" ", waypoints.Select(Describe))}");
        for (var i = 0; i + 1 < waypoints.Count; i++)
        {
            var clear = Panopticon.Navigation.PathOptimizer.IsDirectLinePassable(graph.GetNode(waypoints[i].X, waypoints[i].Y), graph.GetNode(waypoints[i + 1].X, waypoints[i + 1].Y), graph);
            log.Add($"{label} segment {Describe(waypoints[i])}->{Describe(waypoints[i + 1])} bresenhamClear={clear}");
        }

        var samples = SampleRoute(smooth, 0.25f);
        var sampleCells = samples.Select(p => navigation.GetNodeAt(p)).Select(n => (n.X, n.Y)).ToList();
        var distinct = sampleCells.Where((c, i) => i == 0 || sampleCells[i - 1] != c).ToList();
        log.Add($"{label} continuous distinct cells={distinct.Count}: {string.Join(" ", distinct.Select(Describe))}");

        var onClaimed = sampleCells.Count(claimed.Contains);
        var onBlocked = sampleCells.Count(c => !graph.GetNode(c.X, c.Y).IsPassable);
        var insideOutline = samples.Count(p => outlines.Any(o => InsideRing(o, p.Vector2XY())));
        var outlineClearance = samples.Min(p => outlines.Min(o => DistanceToRing(o, p.Vector2XY())));
        var claimClearance = samples.Min(p => target.Cells.Min(c => Vector2.Distance(p.Vector2XY(), NodeWorld(navigation, c).Vector2XY())));
        log.Add($"{label} continuous samples={samples.Count} onClaimedCells={onClaimed} onBlockedCells={onBlocked} insideOutline={insideOutline} minDistanceToOutlineM={outlineClearance:F3} minDistanceToClaimCentreM={claimClearance:F3}");
    }

    // Even-odd rule on the ring's edges.
    private static bool InsideRing(IReadOnlyList<Vector2> ring, Vector2 p)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < ((b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static float DistanceToRing(IReadOnlyList<Vector2> ring, Vector2 p)
    {
        var best = float.MaxValue;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var ab = ring[(i + 1) % ring.Count] - a;
            var lengthSquared = ab.LengthSquared();
            var t = lengthSquared == 0f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / lengthSquared, 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(p, a + (ab * t)));
        }

        return best;
    }

    private sealed record EvidenceScene(ProbeBuilding Target, IReadOnlyList<Vector2[]> Outlines, Vector3 From, Vector3 To, Vector3 CameraEye, Vector3 Centre);

    private sealed class RouteRun
    {
        public int Frames { get; set; }

        public bool Reached { get; set; }

        public bool Moved { get; set; }

        public bool CrossesFootprint { get; set; }

        public int BlockedVisits { get; set; }

        public List<(int X, int Y)> BlockedCells { get; } = new();

        public float MinDistance { get; set; } = float.MaxValue;

        public Vector3 NearestPoint { get; set; }

        public float PlannedDeviationMax { get; set; }

        public List<Vector3> Trajectory { get; } = new();

        public List<(int X, int Y)> Cells { get; } = new();

        public string Summary() =>
            $"frames={Frames} reached={Reached} moved={Moved} crossesFootprint={CrossesFootprint} blockedCellVisits={BlockedVisits} blockedCells=[{string.Join(" ", BlockedCells.Distinct().Select(c => $"({c.X},{c.Y})"))}] minDistanceToCentreM={MinDistance:F1} maxDeviationFromPlannedM={PlannedDeviationMax:F3} distinctCells={Cells.Distinct().Count()}";
    }

    // Selects the probe unit, issues MoveTo through OrderProcessor, and steps the logic until the unit reaches the destination or
    // stops progressing. The planned route from the same start is kept for comparison with the unit's trajectory.
    private static RouteRun RunOrder(Panopticon.Game game, EvidenceScene scene, string png)
    {
        var navigation = game.Scene3D.Navigation;
        var player = game.Scene3D.LocalPlayer;
        var definition = game.AssetStore.ObjectDefinitions.GetByName("AmericaTankCrusader")
            ?? throw new InvalidOperationException("The probe unit definition is missing from the installation.");
        var unit = game.GameLogic.CreateObject(definition, player);
        var start = navigation.GetNodeWorldPosition(navigation.GetNodeAt(scene.From));
        unit.UpdateTransform(start, Quaternion.Identity);
        var planned = navigation.CalculatePath(start, scene.To, out _).ToArray();
        var claimed = new HashSet<(int X, int Y)>(scene.Target.Cells);

        // OrderProcessor applies MoveTo to the player's selection, so the probe unit must be selected first.
        player.SelectUnits(new[] { unit });
        new OrderProcessor(game).Process(new[] { Order.CreateMoveOrder(game.Scene3D.GetPlayerIndex(player), scene.To) });

        var run = new RouteRun { NearestPoint = start };
        var previous = start;
        var lastProgressFrame = 0;
        for (var frame = 0; frame < MaxRouteFrames; frame++)
        {
            game.Update(Array.Empty<InputMessage>());
            var position = unit.Translation;
            run.Frames++;
            run.Trajectory.Add(position);
            if (navigation.GetNodeAt(position) is { } node)
            {
                run.Cells.Add((node.X, node.Y));
            }

            var distanceToCentre = Vector2.Distance(position.Vector2XY(), scene.Centre.Vector2XY());
            if (distanceToCentre < run.MinDistance)
            {
                run.MinDistance = distanceToCentre;
                run.NearestPoint = position;
            }

            if (Vector2.Distance(position.Vector2XY(), previous.Vector2XY()) > 0.01f)
            {
                lastProgressFrame = frame;
            }

            previous = position;
            if (Vector2.Distance(position.Vector2XY(), scene.To.Vector2XY()) < 5f)
            {
                run.Reached = true;
                break;
            }

            if (frame - lastProgressFrame > StalledFrames)
            {
                break;
            }
        }

        run.Moved = run.Trajectory.Any(p => Vector2.Distance(p.Vector2XY(), start.Vector2XY()) > 5f);
        run.PlannedDeviationMax = run.Trajectory.Max(p => DistanceToPolyline(planned, p));
        run.CrossesFootprint = run.Cells.Any(claimed.Contains);
        run.BlockedCells.AddRange(run.Cells.Where(c => !navigation.Graph.GetNode(c.X, c.Y).IsPassable));
        run.BlockedVisits = run.BlockedCells.Count;

        unit.UpdateTransform(run.NearestPoint, Quaternion.Identity);
        SaveFrame(game, scene, planned, run, png);
        player.DeselectUnits();
        unit.Destroy();
        return run;
    }

    private static float DistanceToPolyline(IReadOnlyList<Vector3> line, Vector3 p)
    {
        var best = float.MaxValue;
        for (var i = 0; i + 1 < line.Count; i++)
        {
            best = MathF.Min(best, DistanceToSegment(p.Vector2XY(), line[i].Vector2XY(), line[i + 1].Vector2XY()));
        }

        return best;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        var t = lengthSquared == 0f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / lengthSquared, 0f, 1f);
        return Vector2.Distance(p, a + (ab * t));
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

    // Renders from above, then draws the visible outline (yellow), the unclaimed passable cells that overlap the outline (red),
    // the claimed cells (orange), the planned route (cyan), the unit's trajectory (green), and the unit (magenta) at its trajectory
    // point nearest the footprint centre.
    private static void SaveFrame(Panopticon.Game game, EvidenceScene scene, IReadOnlyList<Vector3> planned, RouteRun run, string png)
    {
        var navigation = game.Scene3D.Navigation;
        game.Scene3D.Camera.SetLookAt(scene.CameraEye, scene.Centre, Vector3.UnitY);
        game.Render();
        var raw = Path.Combine(Path.GetTempPath(), "opencode", "wp1101-evidence", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(raw)!);
        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, raw);

        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(raw);
        var camera = game.Scene3D.Camera;
        var yellow = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 255, 0, 255);
        var orange = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 128, 0, 255);
        var red = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 40, 40, 255);
        var cyan = new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 255, 255, 255);
        var green = new SixLabors.ImageSharp.PixelFormats.Rgba32(64, 255, 64, 255);
        var magenta = new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 255, 255);

        foreach (var ring in scene.Outlines)
        {
            for (var i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                var steps = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(a, b) / 0.5f));
                for (var k = 0; k <= steps; k++)
                {
                    var screen = camera.WorldToScreenPoint(Lift(game, Vector2.Lerp(a, b, k / (float)steps)));
                    PaintSquare(image, (int)screen.X, (int)screen.Y, 1, yellow);
                }
            }
        }

        var claimed = new HashSet<(int X, int Y)>(scene.Target.Cells);
        foreach (var gap in FootprintOverlapCells(game, scene.Outlines).Where(c => !claimed.Contains((c.X, c.Y)) && navigation.Graph.GetNode(c.X, c.Y).IsPassable))
        {
            var screen = camera.WorldToScreenPoint(navigation.GetNodeWorldPosition(navigation.Graph.GetNode(gap.X, gap.Y)));
            PaintSquare(image, (int)screen.X, (int)screen.Y, 2, red);
        }

        foreach (var cell in scene.Target.Cells)
        {
            var screen = camera.WorldToScreenPoint(navigation.GetNodeWorldPosition(navigation.Graph.GetNode(cell.X, cell.Y)));
            PaintSquare(image, (int)screen.X, (int)screen.Y, 3, orange);
        }

        DrawPolyline(image, camera, planned, cyan, 2);
        DrawPolyline(image, camera, run.Trajectory, green, 1);
        var unitScreen = camera.WorldToScreenPoint(run.NearestPoint);
        PaintSquare(image, (int)unitScreen.X, (int)unitScreen.Y, 6, magenta);
        using (var output = File.Create(png))
        {
            image.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }

        File.Delete(raw);
    }

    private static void DrawPolyline(SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> image, Panopticon.Graphics.Cameras.Camera camera, IReadOnlyList<Vector3> points, SixLabors.ImageSharp.PixelFormats.Rgba32 colour, int radius)
    {
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var a = camera.WorldToScreenPoint(points[i]);
            var b = camera.WorldToScreenPoint(points[i + 1]);
            var steps = (int)Math.Ceiling(Vector2.Distance(a.Vector2XY(), b.Vector2XY())) + 1;
            for (var k = 0; k <= steps; k++)
            {
                var p = Vector3.Lerp(a, b, k / (float)steps);
                PaintSquare(image, (int)p.X, (int)p.Y, radius, colour);
            }
        }
    }

    // The navigation node under a 2D point, lifted to the node's terrain height.
    private static Vector3 Lift(Panopticon.Game game, Vector2 point)
    {
        var navigation = game.Scene3D.Navigation;
        var node = navigation.GetNodeAt(new Vector3(point, 0f));
        return node is null ? new Vector3(point, 0f) : navigation.GetNodeWorldPosition(node);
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
