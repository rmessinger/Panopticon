using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// C9c animated stage of <see cref="ThreeKingdomsStaticProofScenario"/>. The installed male01 body and horse body
/// play real clips through the importers and C2 playback. Each topic renders every clip frame twice; the first
/// byte mismatch stops the stage and keeps both frame sets. Only one topic includes the Generals Ranger.
/// </summary>
internal static class ThreeKingdomsAnimatedProof
{
    internal const int ExitOk = 0;
    internal const int ExitSetupError = 1;
    internal const int ExitChecksFailed = 5;
    internal const int ExitDeterminismMismatch = 6;

    /// <summary>Shared output root served by the screenshot viewer. GIFs go here; frames go under <c>frames/</c>.</summary>
    internal const string SharedRoot = "/mnt/pit2/Network Storage/temp";

    private const string Prefix = "tw3k-c9c";
    private const string RangerModelName = "AIRNGR_SKN";
    private const string MaleBodyPath = "variantmeshes/_variantmodels/character/human/male/chinese/merged_vmd/unit_medium_iron_partial_1/unit_medium_iron_partial_1_2.wsmodel";
    private const string HorseBodyPath = "variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel";
    private const string MaleIdlePath = "animations/battle/character/male01/infantry/inf_2h250/active_idles/inf_2h250_idle_active_01.anim";
    private const string MaleAttackPath = "animations/battle/character/male01/infantry/inf_2h250/attacks/inf_2h250_atk_stb_high_03.anim";
    private const string HorseAttackPath = "animations/battle/mount/horse01/hr01_1h095/attack/hr1_1h095_attack_02.anim";

    private const int CaptureSize = 768;
    private const int FramesPerSecond = 20;
    private const float FrameStepSeconds = 1f / FramesPerSecond;
    private const float ElevationRadians = 0f;
    private const float FieldOfViewRadians = 0.45f;
    private const float NdcLimit = 0.9f;
    private const float RangerGapFactor = 0.25f;
    private const float RangerLayoutStepFactor = 0.1f;
    private const double MinRangerGapPixels = 16.0;
    private const int MaxRangerLayoutAttempts = 40;
    private const int FfmpegTimeoutMs = 300_000;
    private const string FfmpegFilter = "split[a][b];[a]palettegen[p];[b][p]paletteuse";

    // Side: camera on -Y. Front: camera on +X. No yaw is applied; the model axes are not verified against the
    // THREE KINGDOMS facing convention, so these labels name the camera position only.
    private const float SideOrbitRadians = -MathF.PI / 2f;
    private const float FrontOrbitRadians = 0f;

    private static readonly Topic[] Topics =
    [
        new("male-idle-side", false, MaleIdlePath, SideOrbitRadians, "side", false),
        new("male-idle-front", false, MaleIdlePath, FrontOrbitRadians, "front", false),
        new("male-attack-side", false, MaleAttackPath, SideOrbitRadians, "side", false),
        new("male-attack-front", false, MaleAttackPath, FrontOrbitRadians, "front", false),
        new("male-attack-side-ranger-scale", false, MaleAttackPath, SideOrbitRadians, "side", true),
        new("horse-attack-side", true, HorseAttackPath, SideOrbitRadians, "side", false),
        new("horse-attack-front", true, HorseAttackPath, FrontOrbitRadians, "front", false),
    ];

    private sealed record Topic(string Name, bool Horse, string ClipPath, float OrbitRadians, string View, bool WithRanger);

    private sealed record Body(string Label, string Path, ImportedModel Imported, Model Runtime, AxisAlignedBoundingBox Bounds, float FootDepth);

    private sealed record Clip(string Path, ImportedAnimation Imported, ModelAnimation Runtime);

    private sealed class Ledger
    {
        public int Failures { get; set; }

        public List<string> Summary { get; } = [];
    }

    internal static int Run(
        GameInstallation installation,
        TestHarnessConfig config,
        string dataDirectory,
        float scale,
        string stamp,
        ITestHarnessReporter reporter)
    {
        if (!Directory.Exists(SharedRoot))
        {
            reporter.Error($"Shared output root '{SharedRoot}' does not exist; animated captures were not written.");
            return ExitSetupError;
        }

        var framesRoot = Path.Combine(SharedRoot, "frames");
        Directory.CreateDirectory(framesRoot);
        var runDirectory = Path.Combine(framesRoot, $"{Prefix}-run-{stamp}");
        if (Directory.Exists(runDirectory))
        {
            reporter.Error($"Run directory '{runDirectory}' already exists; refusing to overwrite.");
            return ExitSetupError;
        }

        Directory.CreateDirectory(runDirectory);
        var ledger = new Ledger();
        foreach (var topic in Topics)
        {
            var code = RenderTopic(topic, installation, config, dataDirectory, scale, framesRoot, stamp, reporter, ledger);
            if (code == ExitDeterminismMismatch)
            {
                WriteGuide(runDirectory, ledger, stamp);
                return ExitDeterminismMismatch;
            }
        }

        WriteGuide(runDirectory, ledger, stamp);
        reporter.Info($"Animated validation guide: {Path.Combine(runDirectory, "validation_guide.md")}");
        return ledger.Failures == 0 ? ExitOk : ExitChecksFailed;
    }

    private static Body? LoadBody(
        string label,
        string path,
        Game game,
        AssetLoadContext loadContext,
        AssetImportContext importContext,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var diagnostics = new ExternalImportDiagnostics();
        var imported = new ThreeKingdomsModelImporter(diagnostics).ImportModel(path, importContext);
        if (imported is null)
        {
            reporter.Error($"{label}: import returned no model for '{path}'.");
            ledger.Failures++;
            return null;
        }

        var meshes = imported.SubObjects.Select(x => x.RenderObject).OfType<ImportedMesh>().ToArray();
        reporter.Info($"{label} body: {meshes.Length} subobjects, {meshes.Sum(m => m.Vertices.Count)} vertices, {meshes.Sum(m => m.Indices.Count / 3)} triangles, from '{path}'.");
        foreach (var binding in Shogun2ProofScenario.EnumerateBindings(imported))
        {
            reporter.Info($"{label} bound {binding.Role}: {binding.ImageSource.VirtualPath}");
            if (Shogun2ProofScenario.IsMissing(binding, importContext))
            {
                reporter.Error($"{label} missing texture: {binding.ImageSource.VirtualPath}");
                ledger.Failures++;
            }
        }

        foreach (var diagnostic in diagnostics.Entries)
        {
            reporter.Info($"{label} material diagnostic: {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}");
        }

        var model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        var bounds = StandaloneModelCapture.ComputeGeometryBounds(game, model, out var footDepth);
        return new Body(label, path, imported, model, bounds, footDepth);
    }

    private static Clip? LoadClip(string path, Body body, AssetImportContext importContext, ITestHarnessReporter reporter, Ledger ledger)
    {
        var imported = new ThreeKingdomsAnimationImporter().ImportAnimation(path, importContext);
        if (imported is null)
        {
            reporter.Error($"Clip import returned no animation for '{path}'.");
            ledger.Failures++;
            return null;
        }

        var hierarchy = new ModelBoneHierarchy(body.Imported.Skeleton);
        var names = imported.Channels.Select(channel => channel.Target.BoneName).ToArray();
        var missing = names.Count(name => !hierarchy.Bones.Any(bone => bone.Name == name));
        var ambiguous = names.Count(name => hierarchy.Bones.Count(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)) > 1);
        reporter.Info(
            $"Clip '{path}' on {body.Label}: duration {imported.Duration.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s, " +
            $"channels {imported.Channels.Count}, missing targets {missing}, ambiguous {ambiguous}.");
        if (missing > 0 || ambiguous > 0)
        {
            reporter.Error($"Clip '{path}' does not bind to {body.Label}: missing {missing}, ambiguous {ambiguous}.");
            ledger.Failures++;
            return null;
        }

        return new Clip(path, imported, ImportedAnimationMaterializer.Materialize(imported));
    }

    private static int RenderTopic(
        Topic topic,
        GameInstallation installation,
        TestHarnessConfig config,
        string dataDirectory,
        float scale,
        string framesRoot,
        string stamp,
        ITestHarnessReporter reporter,
        Ledger ledger)
    {
        var name = $"{Prefix}-{topic.Name}-{stamp}";
        var frameDirectory = Path.Combine(framesRoot, name);
        var gifPath = Path.Combine(SharedRoot, name + ".gif");
        if (Directory.Exists(frameDirectory) || File.Exists(gifPath))
        {
            reporter.Error($"Output '{name}' already exists; refusing to overwrite.");
            ledger.Failures++;
            return ExitChecksFailed;
        }

        // Fresh Game per topic: each capture's OutputColourPass creates a shader set outside the ShaderSetStore
        // cache, consuming a byte-sized store ID that overflows after 256 captures. Existing engine behaviour.
        using var game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
        using var packs = new PackFileSystem(dataDirectory);
        AssetLoadContext current = game.AssetStore.LoadContext;
        var loadContext = new AssetLoadContext(
            new CompositeFileSystem(current.FileSystem, packs), current.Language, current.GraphicsDevice,
            current.StandardGraphicsResources, current.ShaderResources, current.ShaderSetStore, current.AssetStore);
        var importContext = new AssetImportContext(packs, language: null);

        var body = LoadBody(topic.Horse ? "horse" : "male", topic.Horse ? HorseBodyPath : MaleBodyPath, game, loadContext, importContext, reporter, ledger);
        if (body is null)
        {
            return ExitChecksFailed;
        }

        var clip = LoadClip(topic.ClipPath, body, importContext, reporter, ledger);
        if (clip is null)
        {
            return ExitChecksFailed;
        }

        var ranger = topic.WithRanger ? game.AssetStore.Models.GetByName(RangerModelName) : null;
        if (topic.WithRanger && ranger is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found.");
            ledger.Failures++;
            return ExitChecksFailed;
        }

        var rangerBounds = ranger is null ? default : StandaloneModelCapture.ComputeGeometryBounds(game, ranger, out _);

        var passA = Path.Combine(frameDirectory, "a");
        var passB = Path.Combine(frameDirectory, "b");
        Directory.CreateDirectory(passA);
        Directory.CreateDirectory(passB);

        var duration = clip.Runtime.Duration;
        var times = FrameTimes(duration);
        var localBoxes = times
            .Select(t => PosedBounds(body, clip.Runtime, t, StandaloneModelCapture.GroundTransform(body.Bounds, scale, 0f), loadContext))
            .ToList();
        var bodyCentreX = 0f;
        var rangerWorld = Matrix4x4.Identity;
        AxisAlignedBoundingBox? rangerBox = null;
        var layoutNote = "no Ranger";
        if (topic.WithRanger)
        {
            var layout = FitRangerLayout(body, rangerBounds, localBoxes, scale, topic.OrbitRadians);
            if (layout is null)
            {
                reporter.Error($"{name}: no Ranger layout keeps the projected body at least {MinRangerGapPixels} px from the Ranger in every frame.");
                ledger.Failures++;
                return ExitChecksFailed;
            }

            bodyCentreX = layout.BodyCentreX;
            rangerWorld = StandaloneModelCapture.GroundTransform(rangerBounds, 1f, layout.RangerCentreX);
            rangerBox = AxisAlignedBoundingBox.Transform(rangerBounds, rangerWorld);
            layoutNote = $"Ranger layout: body centre X {layout.BodyCentreX.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"Ranger centre X {layout.RangerCentreX.ToString("F3", CultureInfo.InvariantCulture)}, gap {layout.Gap.ToString("F3", CultureInfo.InvariantCulture)} world units " +
                $"(attempt {layout.Attempt}); minimum projected separation {layout.MinGapPixels.ToString("F1", CultureInfo.InvariantCulture)} px " +
                $"over {times.Length} frames (threshold {MinRangerGapPixels.ToString("F0", CultureInfo.InvariantCulture)} px)";
            reporter.Info($"{name}: {layoutNote}.");
        }

        var bodyWorld = StandaloneModelCapture.GroundTransform(body.Bounds, scale, bodyCentreX);
        var boxes = localBoxes.Select(box => ShiftX(box, bodyCentreX)).ToList();
        if (rangerBox is { } placedRanger)
        {
            boxes.Add(placedRanger);
        }

        var fit = Merge(boxes);
        var camera = FrameCamera(fit, topic.OrbitRadians);
        var options = new StandaloneCaptureOptions(
            Camera: camera,
            Lighting: ThreeKingdomsStaticProofScenario.CreateProofLighting(camera.OrbitRadians),
            Background: ThreeKingdomsStaticProofScenario.Background,
            CameraFitBounds: fit,
            GroundComparison: topic.WithRanger);
        var size = new Size(CaptureSize, CaptureSize);

        List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)> Subjects(float seconds)
        {
            var subjects = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>
            {
                (body.Runtime, bodyWorld, instance => PlayToTime(instance, clip.Runtime, seconds)),
            };
            if (topic.WithRanger)
            {
                subjects.Add((ranger!, rangerWorld, null));
            }

            return subjects;
        }

        // First executions after device creation are unstable; a discarded warm-up absorbs them.
        var warmPath = Path.Combine(Path.GetTempPath(), name + "-warmup.png");
        StandaloneModelCapture.Capture(game, Subjects(0f), loadContext, warmPath, size, options);

        var hashesA = new string[times.Length];
        for (var i = 0; i < times.Length; i++)
        {
            var path = Path.Combine(passA, FrameName(i));
            StandaloneModelCapture.Capture(game, Subjects(times[i]), loadContext, path, size, options);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"Frame '{path}' was not written.");
                ledger.Failures++;
                return ExitChecksFailed;
            }

            hashesA[i] = Sha256(path);
        }

        var lines = new List<string> { "frame\ttime_s\tsha256_a\tsha256_b\tbyte_equal" };
        for (var i = 0; i < times.Length; i++)
        {
            var pathA = Path.Combine(passA, FrameName(i));
            var pathB = Path.Combine(passB, FrameName(i));
            StandaloneModelCapture.Capture(game, Subjects(times[i]), loadContext, pathB, size, options);
            if (!File.Exists(pathB) || new FileInfo(pathB).Length == 0)
            {
                reporter.Error($"Frame '{pathB}' was not written.");
                ledger.Failures++;
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), lines);
                return ExitChecksFailed;
            }

            var equal = File.ReadAllBytes(pathA).AsSpan().SequenceEqual(File.ReadAllBytes(pathB));
            var hashB = Sha256(pathB);
            lines.Add($"{i:0000}\t{times[i].ToString("F3", CultureInfo.InvariantCulture)}\t{hashesA[i]}\t{hashB}\t{equal.ToString().ToLowerInvariant()}");
            if (!equal)
            {
                File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), lines);
                reporter.Error(
                    $"SUSPECTED DETERMINISM DEVIATION in {name}: frame {i:0000} (t={times[i].ToString("F3", CultureInfo.InvariantCulture)} s) " +
                    $"differs between pass a and pass b. Both sets are preserved under '{frameDirectory}'. Stopping; not patched.");
                ledger.Failures++;
                return ExitDeterminismMismatch;
            }
        }

        File.WriteAllLines(Path.Combine(frameDirectory, "hashes.tsv"), lines);
        var gifOk = RenderGif(passA, gifPath, reporter);
        if (!gifOk)
        {
            ledger.Failures++;
        }

        var durationText = duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture);
        var lastText = times[^1].ToString("F3", CultureInfo.InvariantCulture);
        var orbitDegrees = (topic.OrbitRadians * 180f / MathF.PI).ToString("0", CultureInfo.InvariantCulture);
        var entry =
            $"{Path.GetFileName(gifPath)}: body {body.Label} ('{body.Path}'), clip '{clip.Path}', view {topic.View} (orbit {orbitDegrees} deg), " +
            $"Ranger {(topic.WithRanger ? "included (scale comparison)" : "absent")}; clip duration {durationText} s; " +
            $"{times.Length} frames at {FramesPerSecond} fps covering t 0.000..{lastText} s; " +
            $"{layoutNote}; frames '{frameDirectory}' (a, b; b byte-identical to a); " +
            $"GIF '{gifPath}' {(gifOk ? "written" : "NOT written")}, one-shot (-loop -1).";
        ledger.Summary.Add(entry);
        reporter.Info($"Topic {name}: {times.Length} frames, duration {durationText} s, gif {(gifOk ? "ok" : "failed")}.");
        return gifOk ? ExitOk : ExitChecksFailed;
    }

    private sealed record RangerLayout(float BodyCentreX, float RangerCentreX, float Gap, double MinGapPixels, int Attempt);

    /// <summary>
    /// Places the body left and the Ranger right on common ground. Starts at the static-proof gap and widens it until
    /// the projected bounds of the body stay more than <see cref="MinRangerGapPixels"/> from the Ranger in every frame.
    /// Body boxes are posed bounds at the rest placement; a layout only moves them along X, so they are reused.
    /// </summary>
    private static RangerLayout? FitRangerLayout(
        Body body,
        AxisAlignedBoundingBox rangerBounds,
        IReadOnlyList<AxisAlignedBoundingBox> localBoxes,
        float scale,
        float orbitRadians)
    {
        var bodyWidth = (body.Bounds.Max.X - body.Bounds.Min.X) * scale;
        var rangerWidth = rangerBounds.Max.X - rangerBounds.Min.X;
        var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        var gap = rangerHeight * RangerGapFactor;
        for (var attempt = 0; attempt < MaxRangerLayoutAttempts; attempt++)
        {
            var total = bodyWidth + rangerWidth + gap;
            var bodyCentreX = -total / 2f + bodyWidth / 2f;
            var rangerCentreX = total / 2f - rangerWidth / 2f;
            var rangerBox = AxisAlignedBoundingBox.Transform(
                rangerBounds, StandaloneModelCapture.GroundTransform(rangerBounds, 1f, rangerCentreX));
            var bodyBoxes = localBoxes.Select(box => ShiftX(box, bodyCentreX)).ToList();
            var view = ViewOf(Merge(bodyBoxes.Append(rangerBox)), FrameCamera(Merge(bodyBoxes.Append(rangerBox)), orbitRadians));
            var rangerRect = ScreenRectOf(rangerBox, view);
            var minGap = bodyBoxes.Min(box => Separation(ScreenRectOf(box, view), rangerRect));
            if (minGap > MinRangerGapPixels)
            {
                return new RangerLayout(bodyCentreX, rangerCentreX, gap, minGap, attempt);
            }

            gap += rangerHeight * RangerLayoutStepFactor;
        }

        return null;
    }

    private static AxisAlignedBoundingBox ShiftX(AxisAlignedBoundingBox box, float dx)
    {
        var shift = new Vector3(dx, 0f, 0f);
        return new AxisAlignedBoundingBox(box.Min + shift, box.Max + shift);
    }

    private readonly record struct ScreenRect(double MinX, double MinY, double MaxX, double MaxY);

    private sealed record ViewFrame(Vector3 Position, Vector3 Forward, Vector3 Right, Vector3 Up, float Tangent);

    private static ViewFrame ViewOf(AxisAlignedBoundingBox fit, StandaloneCaptureCamera camera)
    {
        var (forward, right, up) = CameraBasis(camera.OrbitRadians);
        return new ViewFrame(fit.GetCenter() - forward * camera.Distance, forward, right, up, MathF.Tan(camera.FieldOfViewRadians / 2f));
    }

    /// <summary>Pixel rectangle of a box's projected corners at the capture size; contains the projection of every point in the box.</summary>
    private static ScreenRect ScreenRectOf(AxisAlignedBoundingBox box, ViewFrame view)
    {
        var rect = new ScreenRect(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var corner in Corners(box))
        {
            var local = corner - view.Position;
            var depth = Vector3.Dot(local, view.Forward) * view.Tangent;
            var x = Vector3.Dot(local, view.Right) / depth;
            var y = Vector3.Dot(local, view.Up) / depth;
            var px = (x + 1f) * 0.5 * CaptureSize;
            var py = (1f - y) * 0.5 * CaptureSize;
            rect = new ScreenRect(Math.Min(rect.MinX, px), Math.Min(rect.MinY, py), Math.Max(rect.MaxX, px), Math.Max(rect.MaxY, py));
        }

        return rect;
    }

    /// <summary>Gap in pixels between two rectangles: positive when separated along an axis, negative when overlapping.</summary>
    private static double Separation(ScreenRect a, ScreenRect b)
    {
        return Math.Max(
            Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX),
            Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
    }

    private static float[] FrameTimes(TimeSpan duration)
    {
        var count = (int)MathF.Floor((float)duration.TotalSeconds * FramesPerSecond + 1e-4f) + 1;
        return Enumerable.Range(0, count).Select(i => i * FrameStepSeconds).ToArray();
    }

    private static string FrameName(int index)
    {
        return $"frame-{index:0000}.png";
    }

    private static string Sha256(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    /// <summary>
    /// Camera at the smallest distance whose frustum keeps every fit corner inside <see cref="NdcLimit"/> of the
    /// half-frame. Square aspect; the same camera is used for every frame of a topic.
    /// </summary>
    private static StandaloneCaptureCamera FrameCamera(AxisAlignedBoundingBox fit, float orbitRadians)
    {
        var center = fit.GetCenter();
        var (forward, right, up) = CameraBasis(orbitRadians);
        var tangent = MathF.Tan(FieldOfViewRadians / 2f);
        var distance = 0.5f * Vector3.Distance(center, fit.Max);
        foreach (var corner in Corners(fit))
        {
            var local = corner - center;
            var lateral = MathF.Max(MathF.Abs(Vector3.Dot(local, right)), MathF.Abs(Vector3.Dot(local, up)));
            distance = MathF.Max(distance, lateral / (tangent * NdcLimit) - Vector3.Dot(local, forward));
        }

        return new StandaloneCaptureCamera(orbitRadians, ElevationRadians, distance, FieldOfViewRadians);
    }

    private static (Vector3 Forward, Vector3 Right, Vector3 Up) CameraBasis(float orbitRadians)
    {
        var offset = new Vector3(
            MathF.Cos(ElevationRadians) * MathF.Cos(orbitRadians),
            MathF.Cos(ElevationRadians) * MathF.Sin(orbitRadians),
            MathF.Sin(ElevationRadians));
        var forward = -offset;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var up = Vector3.Cross(right, forward);
        return (forward, right, up);
    }

    private static IEnumerable<Vector3> Corners(AxisAlignedBoundingBox box)
    {
        for (var i = 0; i < 8; i++)
        {
            yield return new Vector3(
                (i & 1) == 0 ? box.Min.X : box.Max.X,
                (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        }
    }

    private static AxisAlignedBoundingBox Merge(IEnumerable<AxisAlignedBoundingBox> boxes)
    {
        AxisAlignedBoundingBox? union = null;
        foreach (var box in boxes)
        {
            union = union is { } current ? AxisAlignedBoundingBox.CreateMerged(current, box) : box;
        }

        return union ?? throw new InvalidOperationException("No boxes to merge.");
    }

    /// <summary>World-space bounds of the deformed vertices at one time, mirroring the C2 skin path the renderer uses.</summary>
    private static AxisAlignedBoundingBox PosedBounds(Body body, ModelAnimation animation, float seconds, Matrix4x4 world, AssetLoadContext loadContext)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var bones = body.Runtime.BoneHierarchy.Bones;

        using var instance = body.Runtime.CreateInstance(loadContext);
        PlayToTime(instance, animation, seconds);
        instance.Update(TimeInterval.Zero);

        var relative = instance.RelativeBoneTransforms;
        for (var i = 0; i < body.Runtime.SubObjects.Length && i < body.Imported.SubObjects.Count; i++)
        {
            if (body.Imported.SubObjects[i].RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            var boneIndex = body.Runtime.SubObjects[i].Bone.Index;
            if (mesh.IsSkinned)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    var position = Vector3.Transform(deformed, world);
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
            else
            {
                var rigid = relative[boneIndex] * world;
                foreach (var vertex in mesh.Vertices)
                {
                    var position = Vector3.Transform(vertex.Position, rigid);
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
        }

        return new AxisAlignedBoundingBox(min, max);
    }

    /// <summary>Steps a fresh animation instance from its start to <paramref name="seconds"/>, so each frame depends only on its time.</summary>
    internal static void PlayToTime(ModelInstance instance, ModelAnimation animation, float seconds)
    {
        var clamped = Math.Clamp(seconds, 0f, (float)animation.Duration.TotalSeconds);
        var animationInstance = instance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new SageRandom());

        animationInstance.Play();

        const int steps = 8;
        var delta = TimeSpan.FromSeconds(clamped / steps);
        for (var i = 0; i < steps; i++)
        {
            animationInstance.Update(new TimeInterval(TimeSpan.Zero, delta));
        }
    }

    internal static bool RenderGif(string frameDirectory, string gifPath, ITestHarnessReporter reporter, int loop = -1, int framesPerSecond = FramesPerSecond)
    {
        var startInfo = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var argument in new[]
                 {
                     "-n",
                     "-loglevel", "error",
                     "-framerate", framesPerSecond.ToString(CultureInfo.InvariantCulture),
                     "-pattern_type", "glob",
                     "-i", Path.Combine(frameDirectory, "frame-*.png"),
                     "-vf", FfmpegFilter,
                     "-loop", loop.ToString(CultureInfo.InvariantCulture),
                     gifPath,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("ffmpeg did not start.");
            if (!process.WaitForExit(FfmpegTimeoutMs))
            {
                process.Kill();
                reporter.Error($"ffmpeg did not finish '{gifPath}' within {FfmpegTimeoutMs} ms.");
                return false;
            }

            if (process.ExitCode != 0 || !File.Exists(gifPath) || new FileInfo(gifPath).Length == 0)
            {
                reporter.Error($"ffmpeg exited with {process.ExitCode} and did not produce '{gifPath}'.");
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            reporter.Error($"ffmpeg is unavailable ({exception.Message}); '{gifPath}' was not written.");
            return false;
        }
    }

    private static void WriteGuide(string runDirectory, Ledger ledger, string stamp)
    {
        var lines = new List<string>
        {
            "# THREE KINGDOMS animated proof (C9c) - validation guide",
            "",
            $"Run stamp: {stamp}. Shared root: '{SharedRoot}'.",
            "Bodies: male01 body and horse body through ThreeKingdomsModelImporter and ImportedModelMaterializer.",
            "Clips: real THREE KINGDOMS clips through ThreeKingdomsAnimationImporter, played by ModelInstance.CreateAnimationInstance (C2).",
            "No weapons, no rider, no charge clip (charge_03 is not a stationary loop and is not used).",
            $"Framing: square {CaptureSize} px per topic, one fixed camera per topic fitted to the union of the posed bounds over every frame.",
            "No yaw or other transform beyond the static proof scale calibration. Side and front are camera positions relative to model axes; the model facing is not verified.",
            "Ranger (AIRNGR_SKN) appears in one scale comparison only. Its spacing is measured: the Ranger gap widens until the projected bounds of the body stay more than 16 px from the Ranger in every frame; scale, orientation, and ground are unchanged.",
            "Playback: every GIF is one-shot (ffmpeg -loop -1, no NETSCAPE loop extension). Clips are not looped because the first and last frames are not verified to match. No keys or root motion are altered to hide a seam.",
            "Body coverage: the male and horse bodies are the imported partial bodies only. Head, hands, and feet are not verified to be present in the import; no composition (C9d) is applied.",
            "Foot placement is not verified. Grounding places the minimum Z of the imported bounds on the ground plane; no foot contact is claimed.",
            "Repeat: every frame is rendered twice (a, b); b is compared byte for byte to a. Repeat equality is a determinism check, not a visual check.",
            "Visual correctness is not asserted by this run. Independent review is required.",
            "",
            "## Topics",
            "",
        };
        lines.AddRange(ledger.Summary.Select(line => "- " + line));
        lines.Add(string.Empty);
        lines.Add($"Failures recorded: {ledger.Failures}.");
        File.WriteAllLines(Path.Combine(runDirectory, "validation_guide.md"), lines);
    }
}
