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
        List<string> hashLines)
    {
        var baseName = $"c13d-{stamp}-{title}-{topic.Slug}";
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
