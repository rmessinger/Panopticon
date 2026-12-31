using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Title-neutral core of the animated Warscape soldier proofs. Owns a fresh <see cref="Game"/> with the title packs layered
/// over the install, clip loading with the bone-target check, engine-posed points, a fixed camera fitted over every frame,
/// captures, and GIF output. A title adapter supplies the composed models, the topics, and the title checks.
/// </summary>
/// <remarks>
/// Camera fits use the same projection as the composed-soldier proofs: a horizontal field of view, with the vertical field
/// scaled by the frame aspect. Fits keep every fitted point inside <see cref="FrameInsideMargin"/> of the frame, so a
/// figure cut by the frame is reported only when the engine projection disagrees with this one.
/// </remarks>
internal static class WarscapeAnimatedProof
{
    internal const int FramesPerSecond = 20;
    internal const float FrameStepSeconds = 1f / FramesPerSecond;
    internal const float FrameInsideMargin = 0.05f;
    internal const int MinimumMotionHashes = 3;

    private const int FitIterations = 80;
    private const float MinFitDistance = 1e-3f;
    private const float MaxFitDistance = 1e6f;

    /// <summary>
    /// One title's inputs to the shared proof: the output slug and log label, the data and other-title variables, the unit,
    /// the seed, and the composer adapter.
    /// </summary>
    internal sealed record ProofTitle(
        string Slug,
        string Label,
        string DataVariable,
        string OtherVariable,
        string Unit,
        int Seed,
        Func<Session, ExternalImportDiagnostics, int, bool, ProofFigure> Compose);

    /// <summary>
    /// One composed soldier: the imported model, the binding that holds the idle and march slots, the expected clip paths,
    /// the logged pick and weapon lines, the weapon sub-object name (null without a weapon), and the pick signature.
    /// </summary>
    internal sealed record ProofFigure(
        ImportedModel Model,
        WarscapeUnitBinding Binding,
        string IdlePath,
        string MarchPath,
        IReadOnlyList<string> PickLines,
        string WeaponLine,
        string? WeaponSubObjectName,
        string Signature);

    /// <summary>A fresh Game with the title packs layered over the install, for one topic.</summary>
    internal sealed class Session : IDisposable
    {
        private readonly PackFileSystem _packs;

        public Session(GameInstallation installation, TestHarnessConfig config, string dataDirectory)
        {
            Game = new Game(installation, config.Renderer, new Configuration { NoAudio = true }, null);
            _packs = new PackFileSystem(dataDirectory);
            AssetLoadContext current = Game.AssetStore.LoadContext;
            Context = new AssetLoadContext(
                new CompositeFileSystem(current.FileSystem, _packs),
                current.Language,
                current.GraphicsDevice,
                current.StandardGraphicsResources,
                current.ShaderResources,
                current.ShaderSetStore,
                current.AssetStore);
            ImportContext = new AssetImportContext(_packs, language: null);
        }

        public Game Game { get; }

        public AssetLoadContext Context { get; }

        public AssetImportContext ImportContext { get; }

        public PackFileSystem Packs => _packs;

        public void Dispose()
        {
            _packs.Dispose();
            Game.Dispose();
        }
    }

    /// <summary>An imported clip, its materialized runtime form, and the frame times at <see cref="FramesPerSecond"/>.</summary>
    internal sealed record Clip(string Path, ImportedAnimation Imported, ModelAnimation Runtime, float[] Times);

    /// <summary>
    /// One model in the scene at a world matrix. An animated subject plays <see cref="Animation"/> at each frame time. A
    /// subject without an import (<see cref="Imported"/> null) is geometry only, given by <see cref="FixedPoints"/>.
    /// </summary>
    internal sealed record Subject(
        string Name,
        Model Runtime,
        ImportedModel? Imported,
        ModelAnimation? Animation,
        Matrix4x4 World,
        IReadOnlyList<Vector3>? FixedPoints = null);

    /// <summary>
    /// One output. A GIF has one frame per entry of <see cref="Times"/>; a still has exactly one. <see cref="CheckFilter"/>
    /// limits the in-frame and height checks to the matching sub-objects. <see cref="FitBox"/> frames a custom box instead of
    /// every subject point.
    /// </summary>
    internal sealed record Topic(
        string Slug,
        bool Gif,
        IReadOnlyList<Subject> Subjects,
        float[] Times,
        float Orbit,
        float Elevation,
        float Fov,
        int Width,
        int Height,
        int MinFigurePixels,
        bool GroundComparison,
        Func<ImportedSubObject, bool>? CheckFilter = null,
        AxisAlignedBoundingBox? FitBox = null,
        bool CutAllowed = false);

    /// <summary>Frame times of a clip, one per frame at <see cref="FramesPerSecond"/>, from 0 through the duration.</summary>
    internal static float[] FrameTimes(TimeSpan duration)
    {
        var count = (int)MathF.Floor((float)duration.TotalSeconds * FramesPerSecond + 1e-4f) + 1;
        return Enumerable.Range(0, count).Select(i => i * FrameStepSeconds).ToArray();
    }

    /// <summary>
    /// Imports and materializes a clip. Every channel target must match exactly one bone of <paramref name="skeleton"/> by
    /// name; a missing or ambiguous target counts a failure and returns null.
    /// </summary>
    internal static Clip? LoadClip(Session session, ImportedSkeleton skeleton, string path, ITestHarnessReporter reporter, ref int failures)
    {
        var diagnostics = new ExternalImportDiagnostics();
        ImportedAnimation? imported = new WarscapeAnimationImporter(diagnostics).ImportAnimation(path, session.ImportContext);
        if (imported is null)
        {
            reporter.Error($"clip '{path}' is not in the packs.");
            failures++;
            return null;
        }

        var targets = imported.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
        var missing = targets.Count(target => CountBones(skeleton, target) == 0);
        var ambiguous = targets.Count(target => CountBones(skeleton, target) > 1);
        reporter.Info(
            $"clip '{path}': duration {imported.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s, " +
            $"channels {imported.Channels.Count}, targets {targets.Count}, missing {missing}, ambiguous {ambiguous}.");
        foreach (ExternalImportDiagnostic entry in diagnostics.Entries)
        {
            reporter.Info($"clip '{path}' diagnostic {entry.Status} '{entry.Reason}'.");
        }

        if (missing > 0 || ambiguous > 0)
        {
            reporter.Error($"clip '{path}' does not bind to the model skeleton: missing {missing}, ambiguous {ambiguous}.");
            failures++;
            return null;
        }

        return new Clip(path, imported, ImportedAnimationMaterializer.Materialize(imported), FrameTimes(imported.Duration));
    }

    /// <summary>
    /// Per sub-object points of one subject at one time, in world space. Bind points (no animation) are the import's
    /// vertices through the world matrix. Animated points come from the engine instance playing the clip, as the renderer skins.
    /// </summary>
    internal static Vector3[][] SubObjectPoints(Session session, Subject subject, float seconds)
    {
        if (subject.Imported is null)
        {
            return [subject.FixedPoints?.ToArray() ?? Array.Empty<Vector3>()];
        }

        var parts = subject.Imported.SubObjects;
        var result = new Vector3[parts.Count][];
        if (subject.Animation is null)
        {
            for (var k = 0; k < parts.Count; k++)
            {
                result[k] = parts[k].RenderObject is ImportedMesh mesh
                    ? mesh.Vertices.Select(vertex => Vector3.Transform(vertex.Position, subject.World)).ToArray()
                    : Array.Empty<Vector3>();
            }

            return result;
        }

        using var instance = subject.Runtime.CreateInstance(session.Context);
        ThreeKingdomsAnimatedProof.PlayToTime(instance, subject.Animation, seconds);
        instance.Update(TimeInterval.Zero);
        var bones = subject.Runtime.BoneHierarchy.Bones;
        var relative = instance.RelativeBoneTransforms;
        for (var k = 0; k < parts.Count; k++)
        {
            result[k] = Array.Empty<Vector3>();
            if (parts[k].RenderObject is not ImportedMesh mesh || k >= subject.Runtime.SubObjects.Length)
            {
                continue;
            }

            var points = new Vector3[mesh.Vertices.Count];
            for (var i = 0; i < points.Length; i++)
            {
                var vertex = mesh.Vertices[i];
                if (mesh.IsSkinned)
                {
                    var deformed =
                        Vector3.Transform(vertex.Position, bones[vertex.BoneIndex0].InverseBindMatrix * relative[vertex.BoneIndex0]) * vertex.BoneWeight0
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex1].InverseBindMatrix * relative[vertex.BoneIndex1]) * vertex.BoneWeight1
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex2].InverseBindMatrix * relative[vertex.BoneIndex2]) * vertex.BoneWeight2
                        + Vector3.Transform(vertex.Position, bones[vertex.BoneIndex3].InverseBindMatrix * relative[vertex.BoneIndex3]) * vertex.BoneWeight3;
                    points[i] = Vector3.Transform(deformed, subject.World);
                }
                else
                {
                    points[i] = Vector3.Transform(vertex.Position, relative[subject.Runtime.SubObjects[k].Bone.Index] * subject.World);
                }
            }

            result[k] = points;
        }

        return result;
    }

    /// <summary>
    /// Bone translations of the clip at a time, in model units, chained through the skeleton as offset * bind. Used for the
    /// logged foot and hip positions; the engine playback is what is rendered.
    /// </summary>
    internal static Vector3[] BonePositions(ImportedAnimation animation, ImportedSkeleton skeleton, float seconds)
    {
        var frame = Math.Max(0, (int)MathF.Round(seconds * FramesPerSecond));
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < skeleton.Bones.Count; b++)
        {
            var bone = skeleton.Bones[b];
            var translation = new Vector3(
                ChannelValue(animation, bone.Name, ImportedAnimationChannelType.TranslationX, frame, bone.BindTranslation.X),
                ChannelValue(animation, bone.Name, ImportedAnimationChannelType.TranslationY, frame, bone.BindTranslation.Y),
                ChannelValue(animation, bone.Name, ImportedAnimationChannelType.TranslationZ, frame, bone.BindTranslation.Z));
            var rotation = ChannelRotation(animation, bone.Name, frame, bone.BindRotation);
            var local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation) * bone.BindLocalMatrix;
            worlds[b] = bone.ParentIndex < 0 ? local : local * worlds[bone.ParentIndex];
        }

        return worlds.Select(world => world.Translation).ToArray();
    }

    /// <summary>
    /// Camera whose distance is the smallest that keeps every point inside the frame margin. Target is the bounds centre of
    /// the points, as <see cref="StandaloneModelCapture.FitCamera"/> places it. Throws when no distance fits.
    /// </summary>
    internal static StandaloneCaptureCamera FrameCamera(IReadOnlyList<Vector3> points, float orbit, float elevation, float fov, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfZero(points.Count);
        var box = AxisAlignedBoundingBox.CreateFromPoints(points);
        var target = StandaloneModelCapture.FitCamera(box).Target;

        bool Fits(float distance)
        {
            var camera = new StandaloneCaptureCamera(orbit, elevation, distance, fov);
            foreach (Vector3 point in points)
            {
                if (!TryProject(point, camera, target, width, height, out Vector2 pixel))
                {
                    return false;
                }

                if (pixel.X < width * FrameInsideMargin || pixel.X > width * (1f - FrameInsideMargin)
                    || pixel.Y < height * FrameInsideMargin || pixel.Y > height * (1f - FrameInsideMargin))
                {
                    return false;
                }
            }

            return true;
        }

        if (!Fits(MaxFitDistance))
        {
            throw new InvalidDataException("the subject cannot be framed by the capture camera.");
        }

        var near = MinFitDistance;
        var far = MaxFitDistance;
        for (var i = 0; i < FitIterations; i++)
        {
            var mid = (near + far) / 2f;
            if (Fits(mid))
            {
                far = mid;
            }
            else
            {
                near = mid;
            }
        }

        return new StandaloneCaptureCamera(orbit, elevation, far, fov);
    }

    /// <summary>Renders every subject at one time to <paramref name="path"/>. Animated subjects play their clip to <paramref name="seconds"/>.</summary>
    internal static void RenderFrame(
        Session session,
        IReadOnlyList<Subject> subjects,
        float seconds,
        string path,
        Size size,
        StandaloneCaptureOptions options)
    {
        var list = new List<(Model Model, Matrix4x4 WorldMatrix, Action<ModelInstance>? ConfigureInstance)>(subjects.Count);
        foreach (Subject subject in subjects)
        {
            Action<ModelInstance>? configure = null;
            if (subject.Animation is { } animation)
            {
                configure = instance => ThreeKingdomsAnimatedProof.PlayToTime(instance, animation, seconds);
            }

            list.Add((subject.Runtime, subject.World, configure));
        }

        StandaloneModelCapture.Capture(session.Game, list, session.Context, path, size, options);
    }

    /// <summary>
    /// Renders one topic: fixed camera, pixel checks (cut by the frame, minimum height), near plane, a discarded warm-up,
    /// one PNG per frame or a still, the GIF for a GIF topic, and the motion check. Hash lines are appended to
    /// <paramref name="hashLines"/>. Returns the number of failed checks; refuses to overwrite.
    /// </summary>
    internal static int RunTopic(
        Session session,
        Topic topic,
        string outputDirectory,
        string title,
        string stamp,
        float scale,
        ITestHarnessReporter reporter,
        List<string> hashLines,
        string filePrefix = "c13d")
    {
        var baseName = $"{filePrefix}-{stamp}-{title}-{topic.Slug}";
        var outPath = Path.Combine(outputDirectory, baseName + (topic.Gif ? ".gif" : ".png"));
        var framesDirectory = Path.Combine(outputDirectory, "frames", baseName);
        if (File.Exists(outPath) || Directory.Exists(framesDirectory))
        {
            reporter.Error($"{baseName}: output already exists; refusing to overwrite.");
            return 1;
        }

        var failures = 0;
        var frames = topic.Times.Length;
        var points = new Vector3[frames][][][];
        for (var i = 0; i < frames; i++)
        {
            points[i] = new Vector3[topic.Subjects.Count][][];
            for (var j = 0; j < topic.Subjects.Count; j++)
            {
                points[i][j] = SubObjectPoints(session, topic.Subjects[j], topic.Times[i]);
            }
        }

        var everything = new List<Vector3>();
        foreach (Vector3[][][] frame in points)
        {
            foreach (Vector3[][] subject in frame)
            {
                foreach (Vector3[] part in subject)
                {
                    everything.AddRange(part);
                }
            }
        }

        IReadOnlyList<Vector3> fitPoints = topic.FitBox is { } fit ? WarscapeUnitProofScenario.Corners(fit).ToList() : everything;
        StandaloneCaptureCamera camera = FrameCamera(fitPoints, topic.Orbit, topic.Elevation, topic.Fov, topic.Width, topic.Height);
        var fitBox = AxisAlignedBoundingBox.CreateFromPoints(fitPoints);
        Vector3 target = StandaloneModelCapture.FitCamera(fitBox).Target;

        for (var j = 0; j < topic.Subjects.Count; j++)
        {
            Subject subject = topic.Subjects[j];
            var minHeight = float.MaxValue;
            var cut = false;
            for (var i = 0; i < frames; i++)
            {
                var inside = new List<Vector3>();
                IReadOnlyList<ImportedSubObject>? parts = subject.Imported?.SubObjects;
                for (var k = 0; k < points[i][j].Length; k++)
                {
                    if (topic.CheckFilter is not null && parts is not null && !topic.CheckFilter(parts[k]))
                    {
                        continue;
                    }

                    inside.AddRange(points[i][j][k]);
                }

                if (inside.Count == 0)
                {
                    continue;
                }

                var minX = float.MaxValue;
                var minY = float.MaxValue;
                var maxX = float.MinValue;
                var maxY = float.MinValue;
                foreach (Vector3 point in inside)
                {
                    if (!TryProject(point, camera, target, topic.Width, topic.Height, out Vector2 pixel))
                    {
                        cut = true;
                        continue;
                    }

                    minX = MathF.Min(minX, pixel.X);
                    minY = MathF.Min(minY, pixel.Y);
                    maxX = MathF.Max(maxX, pixel.X);
                    maxY = MathF.Max(maxY, pixel.Y);
                }

                if (minX < 0f || minY < 0f || maxX > topic.Width || maxY > topic.Height)
                {
                    cut = true;
                }

                minHeight = MathF.Min(minHeight, maxY - minY);
            }

            if (minHeight == float.MaxValue)
            {
                reporter.Error($"{baseName} {subject.Name}: no points to measure.");
                failures++;
                continue;
            }

            reporter.Info(
                $"{baseName} {subject.Name}: projected height min {minHeight.ToString("F1", CultureInfo.InvariantCulture)} px " +
                $"({(minHeight / topic.Height).ToString("P0", CultureInfo.InvariantCulture)} of frame height); cut by frame: {cut}.");
            if (cut && !topic.CutAllowed)
            {
                reporter.Error($"{baseName} {subject.Name}: cut by the frame in at least one frame.");
                failures++;
            }

            if (topic.MinFigurePixels > 0 && minHeight < topic.MinFigurePixels)
            {
                reporter.Error($"{baseName} {subject.Name}: {minHeight:0.0} px tall, below the {topic.MinFigurePixels} px minimum.");
                failures++;
            }
        }

        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fitBox, camera, everything, scale);
        reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(baseName, near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            reporter.Error($"{baseName}: near plane check failed (in front: {near.InFront}; depth step within limit: {near.StepWithinLimit}).");
            failures++;
        }

        var size = new Size(topic.Width, topic.Height);
        StandaloneCaptureOptions options = WarscapeUnitProofScenario.Options(camera, fitBox, near.Near, topic.GroundComparison);
        var warmPath = Path.Combine(Path.GetTempPath(), baseName + "-warmup.png");
        RenderFrame(session, topic.Subjects, topic.Times[0], warmPath, size, options);
        File.Delete(warmPath);

        if (topic.Gif)
        {
            Directory.CreateDirectory(framesDirectory);
        }

        var digests = new List<string>(frames);
        for (var i = 0; i < frames; i++)
        {
            var path = topic.Gif ? Path.Combine(framesDirectory, $"frame-{i:0000}.png") : outPath;
            RenderFrame(session, topic.Subjects, topic.Times[i], path, size, options);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                reporter.Error($"{baseName}: capture '{path}' was not written.");
                return failures + 1;
            }

            var digest = Sha256(path);
            digests.Add(digest);
            hashLines.Add($"{topic.Slug}\t{(topic.Gif ? i.ToString("0000", CultureInfo.InvariantCulture) : "still")}\t{digest}");
        }

        if (topic.Gif)
        {
            if (digests.Distinct(StringComparer.Ordinal).Count() < MinimumMotionHashes)
            {
                reporter.Error($"{baseName}: fewer than {MinimumMotionHashes} distinct frames; no motion.");
                failures++;
            }

            if (!ThreeKingdomsAnimatedProof.RenderGif(framesDirectory, outPath, reporter, loop: 0))
            {
                return failures + 1;
            }

            hashLines.Add($"{topic.Slug}\tgif\t{Sha256(outPath)}");
        }

        reporter.Info($"Topic {baseName}: {frames} frame(s) written to '{outPath}'.");
        return failures;
    }

    internal static string Sha256(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    }

    /// <summary>Screen position under the capture's look-at and field; false when the point is not in front of the eye.</summary>
    private static bool TryProject(Vector3 point, StandaloneCaptureCamera camera, Vector3 target, int width, int height, out Vector2 pixel)
    {
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians));
        Vector3 eye = target + offset * camera.Distance;
        Vector3 forward = Vector3.Normalize(target - eye);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        Vector3 up = Vector3.Cross(right, forward);
        Vector3 delta = point - eye;
        var depth = Vector3.Dot(delta, forward);
        if (depth <= 0f)
        {
            pixel = Vector2.Zero;
            return false;
        }

        var verticalField = camera.FieldOfViewRadians * height / width;
        var focal = (height / 2f) / MathF.Tan(verticalField / 2f);
        pixel = new Vector2(
            width / 2f + Vector3.Dot(delta, right) / depth * focal,
            height / 2f - Vector3.Dot(delta, up) / depth * focal);
        return true;
    }

    // ---- shared proof run -------------------------------------------------------------------------------------------

    private const int SquadSize = 6;
    private const int SquadFiles = 3;
    private const int MinimumSquadDistinctSignatures = 3;
    private const string LeftFoot = "LeftFoot";
    private const string RightFoot = "RightFoot";
    private const string Hips = "Hips";
    private const float FieldOfViewRadians = 0.45f;
    private const float LongLensFovRadians = 0.05f;
    private const float FrontOrbit = 0f;
    private const float SideOrbit = MathF.PI / 2f;
    private const float FrontLeftOrbit = MathF.PI / 4f;
    private const float SquadElevation = 0.2f;
    private const int SingleSize = 1024;
    private const int SquadWidth = 2048;
    private const int SquadHeight = 768;
    private const int MinimumSquadPixels = 250;
    private const float SingleFigureFraction = 0.6f;
    private const float RankSpacingMetres = 1.6f;
    private const float FileSpacingMetres = 1.2f;
    private const float PairGapFactor = 0.25f;
    private const float WeaponBandLowMetres = 0.7f;
    private const float WeaponBandHighMetres = 1.8f;
    private const float HipsTravelMetres = 1.3f;
    private const float HipsTravelToleranceMetres = 0.005f;
    private const float IdleMarchDifferenceMetres = 0.01f;
    private const float OriginFeetToleranceMetres = 0.05f;
    private const float MarchTime1 = 0.35f;
    private const float MarchTime2 = 0.65f;
    private const float MarchTime3 = 1.0f;

    private static readonly float Scale = WarscapeStaticProofScenario.MetreCalibration;

    /// <summary>Shared run settings for every topic.</summary>
    private sealed record ProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        ITestHarnessReporter Reporter,
        ProofTitle Title,
        List<string> Hashes);

    /// <summary>A composed soldier with its materialized runtime model.</summary>
    private sealed record Soldier(ProofFigure Figure, Model Runtime)
    {
        public ImportedModel Imported => Figure.Model;
    }

    /// <summary>
    /// Runs every topic and the motion checks for one title. Returns 0 when every check passes, 1 for a setup error, and 5
    /// when a check fails. Refuses to overwrite an existing output directory.
    /// </summary>
    internal static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter, ProofTitle title)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);
        ArgumentNullException.ThrowIfNull(title);

        string? root = Environment.GetEnvironmentVariable(title.DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {title.DataVariable} to the {title.Label} install root with a data directory.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(title.OtherVariable)))
        {
            reporter.Error($"Unset {title.OtherVariable}; this proof runs {title.Label} only.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{title.DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        string outputDirectory = Path.Combine("artifacts", "proofs", "c13d", $"{stamp}-{title.Slug}");
        if (Directory.Exists(outputDirectory))
        {
            reporter.Error($"Output directory '{outputDirectory}' already exists; refusing to overwrite.");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var run = new ProofRun(
            installation,
            config,
            dataDirectory,
            outputDirectory,
            stamp,
            reporter,
            title,
            new List<string> { "topic\tfile\tsha256" });
        reporter.Info($"c13d {title.Label} run {stamp}: unit {title.Unit}, seed {title.Seed}, figure scale {Scale:0.000} (MetreCalibration).");

        int failures = 0;
        failures += Guard("bind-front", () => BindFront(run), reporter);
        failures += Guard("idle-front", () => IdleFront(run), reporter);
        failures += Guard("march-side", () => MarchView(run, "march-side", SideOrbit, FieldOfViewRadians), reporter);
        failures += Guard("march-front", () => MarchView(run, "march-front", FrontOrbit, LongLensFovRadians), reporter);
        failures += Guard("weapon-front", () => WeaponCloseUp(run, "weapon-front", FrontOrbit), reporter);
        failures += Guard("weapon-side", () => WeaponCloseUp(run, "weapon-side", SideOrbit), reporter);
        failures += Guard("squad-march", () => SquadMarch(run), reporter);
        failures += Guard("scale-ranger", () => ScaleRanger(run), reporter);
        failures += Guard("motion", () => MotionChecks(run), reporter);

        File.WriteAllLines(Path.Combine(outputDirectory, "hashes.tsv"), run.Hashes);
        reporter.Info($"c13d {title.Label} run {stamp}: {failures} failed check(s); outputs in '{outputDirectory}'.");
        return failures == 0 ? 0 : 5;
    }

    // ---- topics -----------------------------------------------------------------------------------------------------

    private static int BindFront(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: false, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, null, Matrix4x4.CreateScale(Scale));
        var topic = new Topic("bind-front", false, [subject], [0f], FrontOrbit, 0f, FieldOfViewRadians, SingleSize, SingleSize,
            MinimumFigure(SingleSize), GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int IdleFront(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, soldier.Figure.IdlePath, selectIdle: true, run.Reporter, ref failures);
        if (idle is null)
        {
            return failures + 1;
        }

        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.CreateScale(Scale));
        var topic = new Topic("idle-front", true, [subject], idle.Times, FrontOrbit, 0f, FieldOfViewRadians, SingleSize, SingleSize,
            MinimumFigure(SingleSize), GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int MarchView(ProofRun run, string slug, float orbit, float fov)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? march = LoadBound(session, soldier, soldier.Figure.MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (march is null)
        {
            return failures + 1;
        }

        LogFeet(march, soldier, run.Reporter);
        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, march.Runtime, Matrix4x4.CreateScale(Scale));
        var topic = new Topic(slug, true, [subject], march.Times, orbit, 0f, fov, SingleSize, SingleSize, 0, GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int WeaponCloseUp(ProofRun run, string slug, float orbit)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: true, run.Reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, soldier.Figure.IdlePath, selectIdle: true, run.Reporter, ref failures);
        string? weaponName = soldier.Figure.WeaponSubObjectName;
        if (idle is null || weaponName is null)
        {
            run.Reporter.Error($"{slug}: no idle clip or no primary weapon in the composed soldier.");
            return failures + 1;
        }

        // Close-up frame: idle frame-0 points at source z 0.7 to 1.8 m (hand on the butt, torso, lower musket). Only these
        // points set the fit. The muzzle and feet may leave the frame for these two topics.
        var subject = new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.CreateScale(Scale));
        var band = SubObjectPoints(session, subject, 0f).SelectMany(part => part)
            .Where(p => p.Z >= WeaponBandLowMetres * Scale && p.Z <= WeaponBandHighMetres * Scale)
            .ToList();
        if (band.Count == 0)
        {
            run.Reporter.Error($"{slug}: no points in the close-up band.");
            return failures + 1;
        }

        var fitBox = AxisAlignedBoundingBox.CreateFromPoints(band);
        var topic = new Topic(slug, false, [subject], [0f], orbit, 0f, FieldOfViewRadians, SingleSize, SingleSize, 0,
            GroundComparison: true,
            CheckFilter: part => string.Equals(part.DisplayName, weaponName, StringComparison.Ordinal),
            FitBox: fitBox,
            CutAllowed: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int SquadMarch(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        var soldiers = new List<Soldier>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, index, attachWeapon: true, run.Reporter, ref failures);
            if (soldier is null)
            {
                return failures + 1;
            }

            soldiers.Add(soldier);
        }

        var signatures = soldiers.Select(soldier => soldier.Figure.Signature).Distinct(StringComparer.Ordinal).Count();
        run.Reporter.Info($"squad: {signatures} distinct pick signature(s) across soldiers 0 to {SquadSize - 1}.");
        if (signatures < MinimumSquadDistinctSignatures)
        {
            run.Reporter.Error($"squad: fewer than {MinimumSquadDistinctSignatures} distinct pick signatures.");
            failures++;
        }

        Clip? march = LoadBound(session, soldiers[0], soldiers[0].Figure.MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (march is null)
        {
            return failures + 1;
        }

        // Two ranks of three: ranks step along +X (depth), files along Y, centred on zero. Front-left camera.
        var subjects = new List<Subject>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            var rank = index / SquadFiles;
            var file = index % SquadFiles;
            var translation = new Vector3(
                rank * RankSpacingMetres * Scale,
                (file - (SquadFiles - 1) / 2f) * FileSpacingMetres * Scale,
                0f);
            Matrix4x4 world = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(translation);
            subjects.Add(new Subject($"soldier {index}", soldiers[index].Runtime, soldiers[index].Imported, march.Runtime, world));
        }

        var topic = new Topic("squad-march", true, subjects, march.Times, FrontLeftOrbit, SquadElevation, FieldOfViewRadians,
            SquadWidth, SquadHeight, MinimumSquadPixels, GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes);
    }

    private static int ScaleRanger(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        var reporter = run.Reporter;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: false, reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, soldier.Figure.IdlePath, selectIdle: true, reporter, ref failures);
        Model? ranger = session.Game.AssetStore.Models.GetByName(WarscapeUnitProofScenario.RangerModelName);
        if (idle is null || ranger is null)
        {
            reporter.Error($"scale-ranger: no idle clip or Generals Ranger '{WarscapeUnitProofScenario.RangerModelName}' model.");
            return failures + 1;
        }

        AxisAlignedBoundingBox rangerBounds = StandaloneModelCapture.ComputeGeometryBounds(session.Game, ranger, out _);
        var rangerHeight = rangerBounds.Max.Z - rangerBounds.Min.Z;
        if (MathF.Abs(rangerBounds.Min.Z) > OriginFeetToleranceMetres)
        {
            reporter.Error("scale-ranger: Generals Ranger origin is not at its feet.");
            failures++;
        }

        var bindBox = AxisAlignedBoundingBox.CreateFromPoints(BindPoints(soldier.Imported).ToList());
        var bindHeight = bindBox.Max.Z - bindBox.Min.Z;
        var idleHeight = Height(SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity),
            0f));
        reporter.Info(
            $"scale-ranger: weapon-free soldier height bind {bindHeight:0.0000} source metres = {bindHeight * Scale:0.0000} m; " +
            $"idle t=0 {idleHeight:0.0000} source metres = {idleHeight * Scale:0.0000} m (metre calibration {Scale:0.0000}).");
        reporter.Info(
            $"scale-ranger: Generals Ranger height {rangerHeight:0.0000} engine units at scale 1; " +
            $"ratio soldier/Ranger bind {bindHeight * Scale / rangerHeight:0.0000}, idle t=0 {idleHeight * Scale / rangerHeight:0.0000}.");
        reporter.Info(
            $"scale-ranger: soldier lowest posed z bind {bindBox.Min.Z:0.0000} source m = {bindBox.Min.Z * Scale:0.0000} units; " +
            $"idle t=0 {SubObjectPoints(session, new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity), 0f).SelectMany(part => part).Min(p => p.Z):0.0000} source m " +
            $"= {SubObjectPoints(session, new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity), 0f).SelectMany(part => part).Min(p => p.Z) * Scale:0.0000} units.");

        Matrix4x4 soldierWorld = Matrix4x4.CreateScale(Scale);
        var soldierBounds = AxisAlignedBoundingBox.Transform(bindBox, soldierWorld);
        var gap = rangerHeight * PairGapFactor;
        var rangerShift = soldierBounds.Min.Y - gap - rangerBounds.Max.Y;
        Matrix4x4 rangerWorld = Matrix4x4.CreateTranslation(0f, rangerShift, 0f);
        var rangerPoints = WarscapeUnitProofScenario.Corners(rangerBounds).Select(p => Vector3.Transform(p, rangerWorld)).ToList();

        var subjects = new List<Subject>
        {
            new("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, soldierWorld),
            new("Generals Ranger", ranger, null, null, rangerWorld, rangerPoints),
        };
        var topic = new Topic("scale-ranger", false, subjects, [0f], FrontOrbit, 0f, LongLensFovRadians, SingleSize, SingleSize, 0,
            GroundComparison: true);
        return failures + RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, reporter, run.Hashes);
    }

    /// <summary>
    /// Hips travel over the march, the forward-most foot at the logged times, and idle against march posed geometry.
    /// Each check that does not hold counts one failure. Distances are source metres (model units, no metre scale).
    /// </summary>
    private static int MotionChecks(ProofRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        var reporter = run.Reporter;
        Soldier? soldier = ComposeSoldier(session, run.Title, diagnostics, 0, attachWeapon: true, reporter, ref failures);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier, soldier.Figure.IdlePath, selectIdle: true, reporter, ref failures);
        Clip? march = LoadBound(session, soldier, soldier.Figure.MarchPath, selectIdle: false, reporter, ref failures);
        if (idle is null || march is null)
        {
            return failures + 1;
        }

        var skeleton = soldier.Imported.Skeleton;
        var bones = skeleton.Bones.ToList();
        var hips = bones.FindIndex(bone => string.Equals(bone.Name, Hips, StringComparison.Ordinal));
        var leftFoot = bones.FindIndex(bone => string.Equals(bone.Name, LeftFoot, StringComparison.Ordinal));
        var rightFoot = bones.FindIndex(bone => string.Equals(bone.Name, RightFoot, StringComparison.Ordinal));
        if (hips < 0 || leftFoot < 0 || rightFoot < 0)
        {
            reporter.Error("motion: the skeleton has no Hips, LeftFoot or RightFoot bone.");
            return failures + 1;
        }

        Vector3 hipsFirst = BonePositions(march.Imported, skeleton, 0f)[hips];
        Vector3 hipsLast = BonePositions(march.Imported, skeleton, march.Times[^1])[hips];
        var travel = Vector3.Distance(hipsFirst, hipsLast);
        reporter.Info(
            $"motion: Hips travel first to last march frame {travel.ToString("0.0000", CultureInfo.InvariantCulture)} source m " +
            $"(x {(hipsLast.X - hipsFirst.X).ToString("0.0000", CultureInfo.InvariantCulture)}).");
        if (MathF.Abs(travel - HipsTravelMetres) > HipsTravelToleranceMetres)
        {
            reporter.Error($"motion: Hips travel {travel:0.0000} m outside {HipsTravelMetres:0.000} +/- {HipsTravelToleranceMetres:0.000}.");
            failures++;
        }

        var forwardFeet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seconds in new[] { 0f, MarchTime1, MarchTime2, MarchTime3 })
        {
            Vector3[] positions = BonePositions(march.Imported, skeleton, seconds);
            var forward = positions[leftFoot].X >= positions[rightFoot].X ? LeftFoot : RightFoot;
            forwardFeet.Add(forward);
            reporter.Info($"motion: t={seconds.ToString("0.00", CultureInfo.InvariantCulture)} s forward-most foot {forward}.");
        }

        if (forwardFeet.Count < 2)
        {
            reporter.Error($"motion: the forward-most foot is always {forwardFeet.Single()} at the logged times.");
            failures++;
        }

        Vector3[] idlePoints = SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, idle.Runtime, Matrix4x4.Identity),
            0f).SelectMany(part => part).ToArray();
        Vector3[] marchPoints = SubObjectPoints(
            session,
            new Subject("soldier", soldier.Runtime, soldier.Imported, march.Runtime, Matrix4x4.Identity),
            0f).SelectMany(part => part).ToArray();
        if (idlePoints.Length == 0 || idlePoints.Length != marchPoints.Length)
        {
            reporter.Error($"motion: idle has {idlePoints.Length} points and march {marchPoints.Length}; cannot compare.");
            return failures + 1;
        }

        var largest = 0f;
        for (var i = 0; i < idlePoints.Length; i++)
        {
            largest = MathF.Max(largest, Vector3.Distance(idlePoints[i], marchPoints[i]));
        }

        reporter.Info($"motion: largest idle to march vertex difference at t=0 {largest.ToString("0.0000", CultureInfo.InvariantCulture)} source m.");
        if (largest < IdleMarchDifferenceMetres)
        {
            reporter.Error($"motion: idle and march posed geometry differ by at most {largest:0.0000} m (need {IdleMarchDifferenceMetres:0.000}).");
            failures++;
        }

        return failures;
    }

    // ---- composition and checks -------------------------------------------------------------------------------------

    /// <summary>
    /// Composes one soldier through the title adapter, logs its picks and weapon and composer diagnostics, materializes it,
    /// and checks its textures and feet. Returns null after a failure has been counted.
    /// </summary>
    private static Soldier? ComposeSoldier(
        Session session,
        ProofTitle title,
        ExternalImportDiagnostics diagnostics,
        int index,
        bool attachWeapon,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        var diagnosticsBefore = diagnostics.Entries.Count;
        ProofFigure figure;
        try
        {
            figure = title.Compose(session, diagnostics, index, attachWeapon);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            reporter.Error($"soldier {index}: composition failed: {exception.Message}");
            failures++;
            return null;
        }

        foreach (string line in figure.PickLines)
        {
            reporter.Info($"soldier {index}: {line}");
        }

        reporter.Info($"soldier {index}: {figure.WeaponLine}");

        for (var i = diagnosticsBefore; i < diagnostics.Entries.Count; i++)
        {
            ExternalImportDiagnostic entry = diagnostics.Entries[i];
            reporter.Info($"soldier {index}: composer diagnostic {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'.");
            if (entry.Reason is "missing_texture" or "unsupported_dds")
            {
                reporter.Error($"soldier {index}: texture diagnostic '{entry.Reason}' at '{entry.Slot ?? "-"}'.");
                failures++;
            }
        }

        failures += CheckTextures(session, figure, index, reporter);

        var feet = figure.Model.SubObjects
            .Where(sub => figure.WeaponSubObjectName is null || !string.Equals(sub.DisplayName, figure.WeaponSubObjectName, StringComparison.Ordinal))
            .Select(sub => sub.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
            .ToList();
        var lowest = AxisAlignedBoundingBox.CreateFromPoints(feet).Min.Z;
        if (MathF.Abs(lowest) > OriginFeetToleranceMetres)
        {
            reporter.Error($"soldier {index}: lowest body vertex {lowest:0.000} from its origin (tolerance {OriginFeetToleranceMetres:0.00}).");
            failures++;
        }

        Model runtime = ImportedModelMaterializer.MaterializeModel(figure.Model, session.Context);
        return new Soldier(figure, runtime);
    }

    /// <summary>Counts a missing bound texture or a material with no bound diffuse texture.</summary>
    internal static int CheckTextures(Session session, ProofFigure figure, int index, ITestHarnessReporter reporter)
    {
        var failures = 0;
        foreach (ImportedTextureBinding binding in Shogun2ProofScenario.EnumerateBindings(figure.Model))
        {
            if (Shogun2ProofScenario.IsMissing(binding, session.ImportContext))
            {
                reporter.Error($"soldier {index}: missing texture {binding.ImageSource.VirtualPath}.");
                failures++;
            }
        }

        foreach (ImportedSubObject sub in figure.Model.SubObjects)
        {
            if (sub.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (ImportedMaterial material in mesh.Materials)
            {
                if (material.PbrMetallicRoughness?.BaseColorTexture is null)
                {
                    reporter.Error($"soldier {index}: '{sub.DisplayName}' has no bound diffuse texture.");
                    failures++;
                }
            }
        }

        return failures;
    }

    /// <summary>Loads the bound idle or march clip after checking that the binding names the expected pack path.</summary>
    private static Clip? LoadBound(
        Session session,
        Soldier soldier,
        string expectedPath,
        bool selectIdle,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        ClipSlotBinding slot = selectIdle ? soldier.Figure.Binding.Idle : soldier.Figure.Binding.March;
        if (slot.Variants.Count == 0 || !string.Equals(slot.Variants[0].File.Path, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            var bound = slot.Variants.Count == 0 ? "none" : slot.Variants[0].File.Path;
            reporter.Error($"bound clip is '{bound}', expected '{expectedPath}'.");
            failures++;
            return null;
        }

        return LoadClip(session, soldier.Imported.Skeleton, expectedPath, reporter, ref failures);
    }

    private static void LogFeet(Clip march, Soldier soldier, ITestHarnessReporter reporter)
    {
        var skeleton = soldier.Imported.Skeleton;
        foreach (var seconds in new[] { 0f, MarchTime1, MarchTime2, MarchTime3 })
        {
            Vector3[] positions = BonePositions(march.Imported, skeleton, seconds);
            var parts = new[] { LeftFoot, RightFoot, Hips }.Select(name =>
            {
                var index = skeleton.Bones.ToList().FindIndex(bone => string.Equals(bone.Name, name, StringComparison.Ordinal));
                return index < 0 ? $"{name} absent" : $"{name} {Fmt(positions[index])}";
            });
            reporter.Info($"march t={seconds.ToString("0.00", CultureInfo.InvariantCulture)} s, model units: {string.Join(", ", parts)}.");
        }
    }

    private static IEnumerable<Vector3> BindPoints(ImportedModel model)
    {
        return model.SubObjects.Select(sub => sub.RenderObject).OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position));
    }

    private static float Height(Vector3[][] parts)
    {
        var box = AxisAlignedBoundingBox.CreateFromPoints(parts.SelectMany(part => part).ToList());
        return box.Max.Z - box.Min.Z;
    }

    private static int MinimumFigure(int size)
    {
        return (int)MathF.Ceiling(size * SingleFigureFraction);
    }

    private static string Fmt(Vector3 v)
    {
        return $"({v.X.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Y.ToString("0.000", CultureInfo.InvariantCulture)}, {v.Z.ToString("0.000", CultureInfo.InvariantCulture)})";
    }

    private static int Guard(string name, Func<int> topic, ITestHarnessReporter reporter)
    {
        try
        {
            return topic();
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            reporter.Error($"{name}: {exception.Message}");
            return 1;
        }
    }

    private static int CountBones(ImportedSkeleton skeleton, string name)
    {
        return skeleton.Bones.Count(bone => string.Equals(bone.Name, name, StringComparison.Ordinal));
    }

    private static float ChannelValue(ImportedAnimation animation, string bone, ImportedAnimationChannelType type, int frame, float fallback)
    {
        var channel = animation.Channels.FirstOrDefault(c => c.Target.BoneName == bone && c.ChannelType == type);
        if (channel is null || channel.Keyframes.Count == 0)
        {
            return fallback;
        }

        return channel.Keyframes[Math.Min(frame, channel.Keyframes.Count - 1)].FloatValue;
    }

    private static Quaternion ChannelRotation(ImportedAnimation animation, string bone, int frame, Quaternion fallback)
    {
        var channel = animation.Channels.FirstOrDefault(c =>
            c.Target.BoneName == bone && c.ChannelType == ImportedAnimationChannelType.Quaternion);
        if (channel is null || channel.Keyframes.Count == 0)
        {
            return fallback;
        }

        return channel.Keyframes[Math.Min(frame, channel.Keyframes.Count - 1)].QuaternionValue;
    }
}
