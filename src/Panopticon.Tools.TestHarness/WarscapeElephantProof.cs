using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Proof for judging EMPIRE elephant skinning error by eye: current skinning (b) against full influence (c), each view from
/// one camera. Stills: charge closeup and side (frame 8, LOD1), walk side (frame 4), and the LOD3 shot (frame 25) closeup
/// and side. GIFs: the walk clip from the side and from the front. Output goes to artifacts/proofs/c13h with a hashes file.
/// </summary>
internal static class WarscapeElephantProof
{
    /// <summary>Scale applied to every world position, as in the other Warscape proofs.</summary>
    internal const float WorldScale = 2.474f;

    private const int ImageSide = 1024;
    private const float FieldOfView = 0.45f;
    private const string DataVariable = "EMPIRE_TOTAL_WAR_PATH";
    private const string Tag = "c13h";
    private const string TitleSlug = "empire-elephant";
    private const string ChargeClip = "animations/animals/elephant/elephant_charge_attack.anim";
    private const string WalkClip = "animations/animals/elephant/elephant_walk.anim";
    private const string ShotClip = "animations/animals/elephant/deaths/elephant_stand_elephant_shot_001.anim";
    private const string Lod3Token = "elephant_lod3";
    private const int ChargeFrame = 8;
    private const int WalkFrame = 4;
    private const int ShotFrame = 25;
    private const double EngineToleranceMm = 0.01;
    private const double AffectedMm = 20.0;
    private const float FrontOrbit = 0f;
    private const float SideOrbit = MathF.PI / 2f;
    private const float ShotOrbit = -MathF.PI / 2f;

    private sealed record ProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        ITestHarnessReporter Reporter,
        ElephantChain Chain,
        List<string> Hashes);

    /// <summary>Runs every view. Returns 0 when every check passes, 1 for a setup error, and 5 when a check fails.</summary>
    public static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);

        string? root = Environment.GetEnvironmentVariable(DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {DataVariable} to the EMPIRE install root with a data directory.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        string outputDirectory = Path.Combine("artifacts", "proofs", Tag, $"{stamp}-{TitleSlug}");
        if (Directory.Exists(outputDirectory))
        {
            reporter.Error($"Output directory '{outputDirectory}' already exists; refusing to overwrite.");
            return 1;
        }

        ElephantChain? chain;
        using (var probe = new WarscapeAnimatedProof.Session(installation, config, dataDirectory))
        {
            chain = WarscapeElephantProofChain.Find(probe.Packs, "elephant");
        }

        if (chain is null)
        {
            reporter.Error("No EMPIRE unit's mount table has skeleton 'elephant' with an animated LOD.");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var run = new ProofRun(installation, config, dataDirectory, outputDirectory, stamp, reporter, chain, ["view\tletter\tframe\tsha256"]);
        reporter.Info($"c13h empire elephant run {stamp}: unit '{chain.UnitKey}', mount_model '{chain.MountModel}', mount table '{chain.MountTable}', " +
                      $"skeleton '{chain.Skeleton}', chosen LOD '{chain.LodPath}', world scale {WorldScale:0.000}, image {ImageSide} px.");
        for (int i = 0; i < chain.LodRows.Count; i++)
        {
            ElephantLodRow row = chain.LodRows[i];
            reporter.Info($"lod row {i}: animated '{row.Key}', filename '{row.File}', range {row.Range.ToString(CultureInfo.InvariantCulture)}.");
        }

        int failures = 0;
        failures += Guard(run, "closeup", () => Still(run, "closeup", chain.LodPath, ChargeClip, ChargeFrame, SideOrbit, EarHead));
        failures += Guard(run, "side", () => Still(run, "side", chain.LodPath, ChargeClip, ChargeFrame, SideOrbit, (mesh, frame) => AllScaled(frame)));
        failures += Guard(run, "walk", () => Still(run, "walk", chain.LodPath, WalkClip, WalkFrame, SideOrbit, (mesh, frame) => AllScaled(frame)));
        failures += Guard(run, "walk-gif-side", () => WalkGif(run, "walk-gif-side", SideOrbit));
        failures += Guard(run, "walk-gif-front", () => WalkGif(run, "walk-gif-front", FrontOrbit));
        failures += Guard(run, "lod3-close", () => Still(run, "lod3-close", Lod3Path(run), ShotClip, ShotFrame, ShotOrbit, (mesh, frame) => Affected(frame)));
        failures += Guard(run, "lod3-side", () => Still(run, "lod3-side", Lod3Path(run), ShotClip, ShotFrame, SideOrbit, (mesh, frame) => AllScaled(frame)));
        File.WriteAllLines(Path.Combine(outputDirectory, "hashes.tsv"), run.Hashes);
        reporter.Info($"c13h empire elephant run {stamp}: {failures} failed check(s); outputs in '{outputDirectory}'.");
        return failures == 0 ? 0 : 5;
    }

    /// <summary>One still view: b and c from one camera fitted to the points that <paramref name="fitRule"/> chooses.</summary>
    private static int Still(
        ProofRun run,
        string name,
        string lodPath,
        string clipPath,
        int frameIndex,
        float orbit,
        Func<ElephantMesh, ElephantFrame, List<Vector3>> fitRule)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        ElephantScene scene = ElephantScene.Open(session, lodPath, clipPath, run.Reporter);
        ElephantFrame frame = scene.Frame(frameIndex);
        CheckEngine(session, scene, frame, name, run.Reporter);
        List<Vector3> fit = fitRule(scene.Mesh, frame);
        StandaloneCaptureCamera camera = WarscapeAnimatedProof.FrameCamera(fit, orbit, 0f, FieldOfView, ImageSide, ImageSide);
        AxisAlignedBoundingBox box = AxisAlignedBoundingBox.CreateFromPoints(fit);
        var view = new ViewCamera(camera, StandaloneModelCapture.FitCamera(box).Target);
        StandaloneCaptureOptions options = NearOptions(run, name, camera, box, AllScaled(frame));
        var size = new Size(ImageSide, ImageSide);
        Warm(session, scene, frame, run, name, options, size);
        foreach ((char letter, ElephantVersion version) in Versions)
        {
            string path = Path.Combine(run.OutputDirectory, $"{BaseName(run, name)}-{letter}.png");
            if (File.Exists(path))
            {
                throw new InvalidDataException($"Refusing to overwrite existing output '{path}'.");
            }

            WarscapeAnimatedProof.RenderFrame(session, [scene.Subject(session, frame, version)], 0f, path, size, options);
            Written(path);
            run.Hashes.Add($"{name}\t{letter}\tstill\t{WarscapeAnimatedProof.Sha256(path)}");
        }

        LogCompare(run, name, scene.Mesh, [frame], view);
        return 0;
    }

    /// <summary>The whole walk clip as one GIF per version: frames of b and c from one camera, then encoded.</summary>
    private static int WalkGif(ProofRun run, string name, float orbit)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        ElephantScene scene = ElephantScene.Open(session, run.Chain.LodPath, WalkClip, run.Reporter);
        ElephantFrame[] frames = Enumerable.Range(0, scene.FrameCount).Select(scene.Frame).ToArray();
        double engine = frames.Max(frame => scene.EngineDifferenceMm(session, frame));
        run.Reporter.Info($"{name}: V1 against the engine over {frames.Length} frame(s): max {engine:0.000000} mm (tolerance {EngineToleranceMm} mm).");
        if (engine > EngineToleranceMm)
        {
            throw new InvalidDataException($"{name}: V1 differs from the engine by {engine:0.000000} mm.");
        }

        List<Vector3> fit = frames.SelectMany(AllScaled).ToList();
        StandaloneCaptureCamera camera = WarscapeAnimatedProof.FrameCamera(fit, orbit, 0f, FieldOfView, ImageSide, ImageSide);
        AxisAlignedBoundingBox box = AxisAlignedBoundingBox.CreateFromPoints(fit);
        var view = new ViewCamera(camera, StandaloneModelCapture.FitCamera(box).Target);
        StandaloneCaptureOptions options = NearOptions(run, name, camera, box, fit);
        var size = new Size(ImageSide, ImageSide);
        Warm(session, scene, frames[0], run, name, options, size);
        foreach ((char letter, ElephantVersion version) in Versions)
        {
            string gifBase = $"{BaseName(run, name)}-{letter}";
            string framesDirectory = Path.Combine(run.OutputDirectory, "frames", gifBase);
            Directory.CreateDirectory(framesDirectory);
            for (int f = 0; f < frames.Length; f++)
            {
                string path = Path.Combine(framesDirectory, $"frame-{f:0000}.png");
                WarscapeAnimatedProof.RenderFrame(session, [scene.Subject(session, frames[f], version)], f * WarscapeAnimatedProof.FrameStepSeconds, path, size, options);
                Written(path);
                run.Hashes.Add($"{name}\t{letter}\t{f}\t{WarscapeAnimatedProof.Sha256(path)}");
            }

            string gif = Path.Combine(run.OutputDirectory, gifBase + ".gif");
            if (!ThreeKingdomsAnimatedProof.RenderGif(framesDirectory, gif, run.Reporter, loop: 0))
            {
                throw new InvalidDataException($"{gifBase}: the GIF was not encoded.");
            }

            Written(gif);
            run.Hashes.Add($"{name}\t{letter}\tgif\t{WarscapeAnimatedProof.Sha256(gif)}");
        }

        LogCompare(run, name, scene.Mesh, frames, view);
        return 0;
    }

    private static readonly (char Letter, ElephantVersion Version)[] Versions =
    [
        ('b', ElephantVersion.Current),
        ('c', ElephantVersion.Full),
    ];

    private static int Guard(ProofRun run, string name, Func<int> body)
    {
        try
        {
            return body();
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            run.Reporter.Error($"{name}: {exception.Message}");
            return 1;
        }
    }

    private static void CheckEngine(WarscapeAnimatedProof.Session session, ElephantScene scene, ElephantFrame frame, string name, ITestHarnessReporter reporter)
    {
        double mm = scene.EngineDifferenceMm(session, frame);
        reporter.Info($"{name}: V1 against the engine at frame {frame.Index}: max {mm:0.000000} mm (tolerance {EngineToleranceMm} mm).");
        if (mm > EngineToleranceMm)
        {
            throw new InvalidDataException($"{name}: V1 differs from the engine by {mm:0.000000} mm at frame {frame.Index}.");
        }
    }

    private static StandaloneCaptureOptions NearOptions(ProofRun run, string name, StandaloneCaptureCamera camera, AxisAlignedBoundingBox box, List<Vector3> everything)
    {
        string baseName = BaseName(run, name);
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(box, camera, everything, WorldScale);
        run.Reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(baseName, near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            throw new InvalidDataException($"{baseName}: near plane check failed (in front: {near.InFront}; depth step within limit: {near.StepWithinLimit}).");
        }

        return WarscapeUnitProofScenario.Options(camera, box, near.Near, true);
    }

    /// <summary>Renders one throwaway frame so the first real capture is not the warm-up.</summary>
    private static void Warm(WarscapeAnimatedProof.Session session, ElephantScene scene, ElephantFrame frame, ProofRun run, string name, StandaloneCaptureOptions options, Size size)
    {
        string warm = Path.Combine(Path.GetTempPath(), BaseName(run, name) + "-warmup.png");
        WarscapeAnimatedProof.RenderFrame(session, [scene.Subject(session, frame, ElephantVersion.Current)], 0f, warm, size, options);
        File.Delete(warm);
    }

    private static void Written(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            throw new InvalidDataException($"'{path}' was not written.");
        }
    }

    /// <summary>
    /// Largest b-c vertex difference in source millimetres over the frames, with its dominant bone, and the largest on-screen
    /// difference under the view camera in pixels, with its bone.
    /// </summary>
    private static void LogCompare(ProofRun run, string name, ElephantMesh mesh, IEnumerable<ElephantFrame> frames, ViewCamera camera)
    {
        double mm = -1.0;
        string mmBone = "-";
        double px = -1.0;
        string pxBone = "-";
        foreach (ElephantFrame frame in frames)
        {
            for (int k = 0; k < frame.Current.Length; k++)
            {
                for (int i = 0; i < frame.Current[k].Length; i++)
                {
                    Vector3 b = frame.Current[k][i];
                    Vector3 c = frame.Full[k][i];
                    if (Vector3.Distance(b, c) * 1000.0 > mm)
                    {
                        mm = Vector3.Distance(b, c) * 1000.0;
                        mmBone = mesh.DominantBone(k, i);
                    }

                    if (Project(b * WorldScale, camera, out Vector2 pb) && Project(c * WorldScale, camera, out Vector2 pc) && Vector2.Distance(pb, pc) > px)
                    {
                        px = Vector2.Distance(pb, pc);
                        pxBone = mesh.DominantBone(k, i);
                    }
                }
            }
        }

        run.Reporter.Info($"{BaseName(run, name)}: largest b-c vertex difference {mm:0.0000} mm (bone '{mmBone}'); " +
                          $"largest on-screen difference {px:0.00} px (bone '{pxBone}') from this camera.");
    }

    /// <summary>Screen position under the capture camera's look-at, field and frame size. False when the point is behind the eye.</summary>
    private static bool Project(Vector3 point, ViewCamera view, out Vector2 pixel)
    {
        StandaloneCaptureCamera camera = view.Camera;
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians));
        Vector3 eye = view.Target + offset * camera.Distance;
        Vector3 forward = Vector3.Normalize(view.Target - eye);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        Vector3 up = Vector3.Cross(right, forward);
        Vector3 delta = point - eye;
        float depth = Vector3.Dot(delta, forward);
        if (depth <= 0f)
        {
            pixel = Vector2.Zero;
            return false;
        }

        float focal = (ImageSide / 2f) / MathF.Tan(camera.FieldOfViewRadians / 2f);
        pixel = new Vector2(
            ImageSide / 2f + Vector3.Dot(delta, right) / depth * focal,
            ImageSide / 2f - Vector3.Dot(delta, up) / depth * focal);
        return true;
    }

    private static string BaseName(ProofRun run, string name)
    {
        return $"{Tag}-{run.Stamp}-{TitleSlug}-{name}";
    }

    private static string Lod3Path(ProofRun run)
    {
        return run.Chain.LodFiles.First(file => file.Contains(Lod3Token, StringComparison.OrdinalIgnoreCase));
    }

    private static List<Vector3> AllScaled(ElephantFrame frame)
    {
        return Scaled(frame.Current, null).Concat(Scaled(frame.Full, null)).ToList();
    }

    private static List<Vector3> EarHead(ElephantMesh mesh, ElephantFrame frame)
    {
        bool[][] mask = mesh.EarHeadMask();
        return Scaled(frame.Current, mask).Concat(Scaled(frame.Full, mask)).ToList();
    }

    /// <summary>Both versions of every vertex whose b-c difference exceeds <see cref="AffectedMm"/>.</summary>
    private static List<Vector3> Affected(ElephantFrame frame)
    {
        return Enumerable.Range(0, frame.Current.Length).SelectMany(k => Enumerable.Range(0, frame.Current[k].Length)
            .Where(i => Vector3.Distance(frame.Current[k][i], frame.Full[k][i]) * 1000.0 > AffectedMm)
            .SelectMany(i => new[] { frame.Current[k][i] * WorldScale, frame.Full[k][i] * WorldScale })).ToList();
    }

    private static List<Vector3> Scaled(Vector3[][] positions, bool[][]? mask)
    {
        var result = new List<Vector3>();
        for (int k = 0; k < positions.Length; k++)
        {
            for (int i = 0; i < positions[k].Length; i++)
            {
                if (mask is null || mask[k][i])
                {
                    result.Add(positions[k][i] * WorldScale);
                }
            }
        }

        return result;
    }

    private sealed record ViewCamera(StandaloneCaptureCamera Camera, Vector3 Target);
}
