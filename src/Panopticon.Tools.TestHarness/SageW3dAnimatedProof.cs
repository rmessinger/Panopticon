using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.FileFormats.W3d;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Animated stage of <see cref="SageW3dProofScenario"/>. Each clip in <see cref="Plan"/> is imported from its W3D
/// file, its channels are bound by pivot name, and every frame is one fresh animation instance advanced once to the
/// frame's exact time. Posed geometry is computed on the CPU from the same instances the renderer draws. Each clip
/// runs twice, each pass in a fresh <see cref="Game"/>, and every frame must match byte for byte.
/// </summary>
internal static class SageW3dAnimatedProof
{
    internal const string AnimatedDirectoryName = "animated";
    internal const string ThreeQuarterLabel = "three-quarter";

    private const float FrustumFarDistance = 1000f;
    private const int MaxCullingRounds = 3;
    private const string PassBDirectoryName = "sage-w3d-animated-pass-b";

    /// <summary>Clips the animated stage captures. Shared by the scenario and the import tests.</summary>
    internal static readonly IReadOnlyList<AnimatedClipPlan> Plan =
    [
        new(SageGame.Bfme, "gumaarms_skn", "gumaarms_skl", "gumaarms_flla", SideView: false),
        new(SageGame.Bfme, "mumumakil_skn", "mumumakil_skl", "mumumakil_idla", SideView: false),
        new(SageGame.Bfme, "mumumakil_skn", "mumumakil_skl", "mumumakil_runa", SideView: true),
        new(SageGame.Bfme2, "aucrshp_s1_skn", "aucrshp_s1_skl", "aucrshp_s1_idla", SideView: false),
        new(SageGame.Bfme2Rotwk, "kuorcrider_skn", "kuorcrider_skl", "kuorcrider_gbda", SideView: true),
        new(SageGame.Bfme2Rotwk, "kuorcrider_skn", "kuorcrider_skl", "kuorcrider_idla", SideView: true),
    ];

    /// <summary>Removes the previous animated output. Called once at the start of every run.</summary>
    internal static void ResetOutput(string outputDirectory)
    {
        var root = Path.Combine(outputDirectory, AnimatedDirectoryName);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);
    }

    /// <summary>Runs every planned clip of one game. Returns 0 when every check passes, otherwise 5.</summary>
    internal static int RunGame(
        string key,
        SageGame game,
        GameInstallation installation,
        GameInstallation generals,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string outputDirectory,
        List<string> report)
    {
        var entries = Plan.Where(entry => entry.Game == game).ToList();
        if (entries.Count == 0)
        {
            return 0;
        }

        var animatedRoot = Path.Combine(outputDirectory, AnimatedDirectoryName);
        Directory.CreateDirectory(animatedRoot);
        report.Add(string.Empty);
        report.Add($"animated {key}");

        var exitCode = 0;
        foreach (var entry in entries)
        {
            var name = ClipName(key, entry);
            try
            {
                if (RunClip(key, entry, installation, generals, config, reporter, animatedRoot, report) > 0)
                {
                    exitCode = 5;
                }
            }
            catch (Exception exception)
            {
                reporter.Error($"{name}: {exception.Message}");
                report.Add($"animated clip {name}: aborted with an exception");
                exitCode = 5;
            }
        }

        return exitCode;
    }

    /// <summary>
    /// Binds a W3D clip to a model by name. Each channel's pivot index is looked up in the clip hierarchy and
    /// re-addressed by that pivot's name; keyframes are passed through unchanged. Throws when a pivot is outside
    /// the hierarchy, or when the model has no bone of that name (or more than one, differing only by case).
    /// </summary>
    internal static ImportedAnimation BindToPivotNames(
        ImportedAnimation animation,
        IReadOnlyList<string> pivotNames,
        IReadOnlyList<string> boneNames)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(pivotNames);
        ArgumentNullException.ThrowIfNull(boneNames);

        var boneCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in boneNames)
        {
            boneCounts[bone] = boneCounts.GetValueOrDefault(bone) + 1;
        }

        var channels = new List<ImportedAnimationChannel>(animation.Channels.Count);
        for (var i = 0; i < animation.Channels.Count; i++)
        {
            var channel = animation.Channels[i];
            if (channel.Target.Kind != ImportedAnimationTargetKind.DirectIndex)
            {
                throw new InvalidDataException(
                    $"Animation '{animation.Name}' channel {i} has a {channel.Target.Kind} target; W3D clips address pivots by index.");
            }

            var pivot = channel.Target.DirectIndex;
            if (pivot >= pivotNames.Count)
            {
                throw new InvalidDataException(
                    $"Animation '{animation.Name}' channel {i} targets pivot {pivot}, outside the {pivotNames.Count}-pivot hierarchy.");
            }

            var pivotName = pivotNames[pivot];
            var matches = boneCounts.GetValueOrDefault(pivotName);
            if (matches == 0)
            {
                throw new InvalidDataException(
                    $"Animation '{animation.Name}' channel {i} targets pivot {pivot} '{pivotName}', which the model has no bone of that name.");
            }

            if (matches > 1)
            {
                throw new InvalidDataException(
                    $"Animation '{animation.Name}' channel {i} targets pivot {pivot} '{pivotName}', which matches {matches} bones of the model differing only by case.");
            }

            channels.Add(new ImportedAnimationChannel(
                ImportedAnimationTarget.CreateBoneName(pivotName),
                channel.ChannelType,
                channel.Keyframes,
                channel.Interpolation));
        }

        return new ImportedAnimation(animation.Name, animation.Duration, channels, animation.MorphChannels);
    }

    /// <summary>Pivot names of a skeleton W3D file, in pivot index order.</summary>
    internal static IReadOnlyList<string> ReadPivotNames(FileSystem fileSystem, IPathResolver resolver, string skeleton)
    {
        var hierarchy = SageW3dProofScenario.LoadW3d(fileSystem, resolver, skeleton).Hierarchy
            ?? throw new InvalidDataException($"Skeleton '{skeleton}' has no hierarchy chunk.");
        return hierarchy.Pivots.Items.Select(pivot => pivot.Name).ToList();
    }

    private static int RunClip(
        string key,
        AnimatedClipPlan entry,
        GameInstallation installation,
        GameInstallation generals,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string animatedRoot,
        List<string> report)
    {
        var name = ClipName(key, entry);
        var passBRoot = Path.Combine(Path.GetTempPath(), PassBDirectoryName, name);
        if (Directory.Exists(passBRoot))
        {
            Directory.Delete(passBRoot, recursive: true);
        }

        Directory.CreateDirectory(passBRoot);

        var first = RunPass(key, entry, installation, generals, config, animatedRoot, writeOutputs: true, reporter);
        var second = RunPass(key, entry, installation, generals, config, passBRoot, writeOutputs: false, reporter);
        var failures = first.Failures.Concat(second.Failures).ToList();

        report.Add(string.Empty);
        report.Add($"animated clip {name}");
        report.AddRange(first.Lines);
        var identical = true;
        for (var v = 0; v < first.Views.Count; v++)
        {
            var passA = first.Views[v];
            var passB = second.Views[v];
            var differing = new List<string>();
            for (var i = 0; i < passA.FrameCount; i++)
            {
                var fileName = FrameName(i);
                var pathA = Path.Combine(passA.FrameDirectory, fileName);
                var pathB = Path.Combine(passB.FrameDirectory, fileName);
                if (!File.Exists(pathB) || !File.ReadAllBytes(pathA).AsSpan().SequenceEqual(File.ReadAllBytes(pathB)))
                {
                    differing.Add(fileName);
                }
            }

            if (differing.Count == 0)
            {
                report.Add($"  two-pass {passA.Label}: {passA.FrameCount} of {passA.FrameCount} frames byte-identical");
            }

            if (differing.Count > 0)
            {
                identical = false;
                report.Add($"  two-pass {passA.Label}: {differing.Count} of {passA.FrameCount} frames differ: {string.Join(", ", differing)}");
                failures.Add($"{name} {passA.Label}: {differing.Count} frames differ between the two passes ({string.Join(", ", differing)}).");
            }
        }

        if (identical)
        {
            Directory.Delete(passBRoot, recursive: true);
        }

        foreach (var failure in failures)
        {
            reporter.Error(failure);
        }

        reporter.Info($"animated {name}: {first.Views.Sum(view => view.FrameCount)} frames across {first.Views.Count} views, {failures.Count} failed checks.");
        return failures.Count;
    }

    private static PassResult RunPass(
        string key,
        AnimatedClipPlan entry,
        GameInstallation installation,
        GameInstallation generals,
        TestHarnessConfig config,
        string outputRoot,
        bool writeOutputs,
        ITestHarnessReporter reporter)
    {
        var name = ClipName(key, entry);
        var lines = new List<string>();
        var failures = new List<string>();

        // Fresh Game per clip per pass (OP #1306): each pass starts from the same engine state.
        using var game = new Game(generals, config.Renderer, new Configuration { NoAudio = true }, null);
        var host = game.AssetStore.LoadContext;
        using var sourceFileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        var importer = strategy.ModelImporter
            ?? throw new InvalidOperationException($"{key}: load strategy has no model importer.");
        var importContext = new AssetImportContext(sourceFileSystem, SageW3dProofScenario.Language);
        var resolver = SageW3dProofScenario.ModelResolverFor(entry.Game);

        var imported = importer.ImportModel(entry.Model, importContext)
            ?? throw new InvalidOperationException($"{name}: import returned null for '{entry.Model}'.");
        var textureNames = SageW3dProofScenario.TextureNamesOf(imported)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var install = SageTextureInstaller.Install(
            game,
            sourceFileSystem,
            strategy,
            SageTextureInstaller.ResolverFor(entry.Game),
            SageW3dProofScenario.Language,
            textureNames);
        if (install.Unresolved.Count > 0)
        {
            throw new InvalidDataException($"{name}: unresolved texture '{install.Unresolved[0]}'.");
        }

        var model = ImportedModelMaterializer.MaterializeModel(imported, host);
        if (model.SubObjects.Length != imported.SubObjects.Count)
        {
            throw new InvalidDataException(
                $"{name}: materialized {model.SubObjects.Length} sub-objects for {imported.SubObjects.Count} imported sub-objects.");
        }

        var effectful = imported.SubObjects
            .Select(subObject => subObject.RenderObject)
            .OfType<ImportedMesh>()
            .Any(SageW3dProofScenario.IsEffectMesh);
        var measureModel = effectful
            ? ImportedModelMaterializer.MaterializeModel(SageW3dProofScenario.WithEffectsHidden(imported), host)
            : model;

        var clipName = $"{entry.Skeleton}.{entry.Clip}";
        var clip = new W3dAnimationImporter(resolver).ImportAnimation(clipName, importContext)
            ?? throw new InvalidDataException($"{name}: no animation imported for '{clipName}'.");
        var frameInfo = ReadFrameInfo(SageW3dProofScenario.LoadW3d(sourceFileSystem, resolver, entry.Clip), name);
        var (frameCount, frameRate) = frameInfo;
        var expectedDuration = TimeSpan.FromSeconds(frameCount / (double)frameRate);
        if (Math.Abs((clip.Duration - expectedDuration).TotalMilliseconds) > 1.0)
        {
            throw new InvalidDataException(
                $"{name}: imported duration {clip.Duration} differs from {frameCount} frames at {frameRate} fps.");
        }

        var pivotNames = ReadPivotNames(sourceFileSystem, resolver, entry.Skeleton);
        var boneNames = imported.Skeleton.Bones.Select(bone => bone.Name).ToList();
        var bound = BindToPivotNames(clip, pivotNames, boneNames);
        if (bound.Channels.Count != clip.Channels.Count)
        {
            throw new InvalidDataException($"{name}: bound {bound.Channels.Count} of {clip.Channels.Count} channels.");
        }

        var animation = ImportedAnimationMaterializer.Materialize(bound);
        var binding = animation.Bind(model);
        if (binding.Clips.Length != clip.Channels.Count)
        {
            throw new InvalidDataException(
                $"{name}: runtime binding has {binding.Clips.Length} clips for {clip.Channels.Count} channels.");
        }

        var times = Enumerable.Range(0, frameCount)
            .Select(i => TimeSpan.FromSeconds(i / (double)frameRate))
            .ToList();
        var poses = times.Select(time => PoseFrame(game, model, imported, host, animation, time)).ToList();
        var union = UnionOf(poses);
        var bindBoxes = poses
            .SelectMany(pose => pose.Meshes)
            .GroupBy(mesh => mesh.Index)
            .ToDictionary(group => group.Key, group => group.First().Bind);
        var context = new ClipContext(
            name, game, model, measureModel, effectful, host, animation, times, frameRate, poses, union, bindBoxes);

        if (writeOutputs)
        {
            lines.Add($"  skeleton {entry.Skeleton}, clip {entry.Clip}: frames {frameCount}, fps {frameRate}, " +
                $"duration {Format(clip.Duration.TotalSeconds)} s, frame i at t = i / {frameRate} s");
            lines.Add($"  channels {clip.Channels.Count}: {ChannelCounts(clip)}");
            lines.Add($"  visibility channel pivots: {VisibilityPivots(bound)}");
            lines.Add($"  missing targets 0; bound clips {binding.Clips.Length} of {clip.Channels.Count} channels");
            lines.AddRange(TwoBoneLines(imported));
            lines.Add($"  seam: max posed-vertex distance, frame 0 to frame {frameCount - 1}: " +
                $"{Source(SeamDistance(poses))} source units");
            lines.Add(RootMotionLine(model, poses));
        }

        var viewPlans = new List<ViewPlan>
        {
            new(ThreeQuarterLabel, string.Empty, SageW3dProofScenario.ThreeQuarterOrbitRadians, SageW3dProofScenario.ThreeQuarterElevationRadians),
        };
        if (entry.SideView)
        {
            viewPlans.Add(new ViewPlan("side", "-side", MathF.PI / 2f, 0f));
        }

        var results = new List<ViewResult>();
        foreach (var view in viewPlans)
        {
            var outcome = RenderView(context, view, outputRoot, writeOutputs, reporter);
            lines.AddRange(outcome.Lines);
            failures.AddRange(outcome.Failures);
            results.Add(outcome.Result);
        }

        return new PassResult(lines, failures, results);
    }

    private static ViewOutcome RenderView(
        ClipContext context,
        ViewPlan view,
        string outputRoot,
        bool writeOutputs,
        ITestHarnessReporter reporter)
    {
        var lines = new List<string>();
        var failures = new List<string>();
        var frameCount = context.Times.Count;
        var frameDirectory = Path.Combine(outputRoot, context.Name + view.Suffix);
        var size = new Size(SageW3dProofScenario.CaptureSize, SageW3dProofScenario.CaptureSize);

        // Fit: the posed union, widened by the bind box of any skinned mesh the engine would cull (OP #1324).
        var extra = new SortedDictionary<int, AxisAlignedBoundingBox>();
        var initialCulled = new List<CulledMesh>();
        var resolved = true;
        var checkedCount = 0;
        AxisAlignedBoundingBox fit;
        SageW3dProofScenario.LongLens lens;
        Matrix4x4 viewProjection;
        for (var round = 0; ; round++)
        {
            fit = extra.Values.Aggregate(context.Union, (accumulated, box) => AxisAlignedBoundingBox.CreateMerged(accumulated, box));
            lens = SageW3dProofScenario.CreateLongLens(fit, view.Orbit, view.Elevation);
            viewProjection = FrustumViewProjection(fit.GetCenter(), lens);
            var culled = FindCulled(context.Poses, viewProjection, out checkedCount);
            if (round == 0)
            {
                initialCulled = culled;
            }

            if (culled.Count == 0)
            {
                break;
            }

            if (culled.Any(mesh => extra.ContainsKey(mesh.Index)) || round == MaxCullingRounds)
            {
                resolved = false;
                break;
            }

            foreach (var mesh in culled)
            {
                extra[mesh.Index] = context.BindBoxes[mesh.Index];
            }
        }

        if (initialCulled.Count == 0)
        {
            lines.Add($"  culling {view.Label}: pass ({checkedCount} skinned visible mesh-frames inside the camera frustum)");
        }
        else
        {
            var detail = string.Join("; ", initialCulled.Select(mesh =>
                $"{mesh.Name} culled on {mesh.Count} frames ({mesh.First}..{mesh.Last})"));
            lines.Add($"  culling {view.Label}: {detail}; bind box added to the camera fit; " +
                (resolved ? "re-check pass" : "re-check still culled"));
        }

        if (!resolved)
        {
            failures.Add($"{context.Name} {view.Label}: a skinned mesh is still culled after its bind box was added to the fit.");
        }

        lines.Add($"  camera {view.Label}: orbit {Format(view.Orbit * 180.0 / Math.PI)} deg, elevation {Format(view.Elevation * 180.0 / Math.PI)} deg, " +
            $"fov-deg {Format(lens.Camera.FieldOfViewRadians * 180.0 / Math.PI)}, distance {Source(lens.Camera.Distance)} source units, " +
            $"near {Source(lens.NearPlane)} source units");

        var options = new StandaloneCaptureOptions(
            Camera: lens.Camera,
            CameraFitBounds: fit,
            Background: SageW3dProofScenario.BackgroundColour,
            NearPlaneDistance: lens.NearPlane);

        Directory.CreateDirectory(frameDirectory);
        var warmupPath = Path.Combine(Path.GetTempPath(), $"sage-w3d-animated-warmup-{context.Name}{view.Suffix}.png");
        StandaloneModelCapture.Capture(
            context.Game, context.Model, context.Host, warmupPath, size, ConfigureFrame(context.Animation, context.Times[0]), options: options);
        for (var i = 0; i < frameCount; i++)
        {
            StandaloneModelCapture.Capture(
                context.Game,
                context.Model,
                context.Host,
                Path.Combine(frameDirectory, FrameName(i)),
                size,
                ConfigureFrame(context.Animation, context.Times[i]),
                options: options);
        }

        var missing = Enumerable.Range(0, frameCount).Count(i => !File.Exists(Path.Combine(frameDirectory, FrameName(i))));
        if (missing > 0)
        {
            failures.Add($"{context.Name}{view.Suffix}: {missing} frames were not written.");
        }

        if (writeOutputs && view.Label == ThreeQuarterLabel)
        {
            if (context.Effectful)
            {
                var measureWarmup = Path.Combine(Path.GetTempPath(), $"sage-w3d-animated-measure-warmup-{context.Name}.png");
                StandaloneModelCapture.Capture(
                    context.Game, context.MeasureModel, context.Host, measureWarmup, size, ConfigureFrame(context.Animation, context.Times[0]), options: options);
            }

            var stills = new[] { ("first", 0), ("mid", (frameCount - 1) / 2), ("last", frameCount - 1) };
            foreach (var (tag, index) in stills)
            {
                var framePath = Path.Combine(frameDirectory, FrameName(index));
                File.Copy(framePath, Path.Combine(outputRoot, $"{context.Name}-{tag}.png"));

                var measurePath = framePath;
                if (context.Effectful)
                {
                    measurePath = Path.Combine(Path.GetTempPath(), $"sage-w3d-animated-measure-{context.Name}-{tag}.png");
                    StandaloneModelCapture.Capture(
                        context.Game,
                        context.MeasureModel,
                        context.Host,
                        measurePath,
                        size,
                        ConfigureFrame(context.Animation, context.Times[index]),
                        options: options);
                }

                var solid = context.Poses[index].Meshes
                    .Where(mesh => !mesh.Effect)
                    .SelectMany(mesh => mesh.Points)
                    .ToList();
                if (solid.Count == 0)
                {
                    throw new InvalidDataException($"{context.Name}: frame {index} has no non-effect geometry.");
                }

                var extent = SageW3dProofScenario.ProjectExtent(solid, viewProjection);
                var (top, bottom) = SageW3dProofScenario.MeasureSilhouette(measurePath, 0, SageW3dProofScenario.CaptureSize - 1);
                var check = new SageW3dProofScenario.Check(
                    $"{context.Name}-{tag}.png", view.Label, extent, top, bottom, SageW3dProofScenario.ToleranceFor(extent));
                lines.Add($"  {SageW3dProofScenario.CheckLine(check)}");
                if (!check.Passed)
                {
                    failures.Add($"{context.Name} {view.Label}: {check.FileName} rows measured {top}..{bottom}, " +
                        $"expected {check.ExpectedTop}..{check.ExpectedBottom} (tolerance {check.Tolerance}).");
                }
            }
        }

        if (writeOutputs)
        {
            var gifPath = Path.Combine(outputRoot, context.Name + view.Suffix + ".gif");
            var gifOk = ThreeKingdomsAnimatedProof.RenderGif(
                frameDirectory, gifPath, reporter, loop: 0, framesPerSecond: context.FrameRate);
            var gifName = Path.GetFileName(gifPath);
            lines.Add($"  gif {gifName}: {(gifOk ? "written" : "not written")}, {frameCount} frames at {context.FrameRate} fps, loop 0");
            if (!gifOk)
            {
                failures.Add($"{context.Name}{view.Suffix}: GIF '{gifName}' was not written.");
            }
        }

        return new ViewOutcome(new ViewResult(view.Label, frameDirectory, frameCount), lines, failures);
    }

    /// <summary>
    /// Poses one frame on the CPU, mirroring the render path: hidden-bone and hidden-mesh culling, the
    /// muzzle-flash hide the capture applies, then one animation update and the zero-time update the capture runs.
    /// Two-bone vertices take their second position from the secondary (Position1) geometry.
    /// </summary>
    private static FramePose PoseFrame(
        Game game,
        Model model,
        ImportedModel imported,
        AssetLoadContext host,
        ModelAnimation animation,
        TimeSpan time)
    {
        using var instance = model.CreateInstance(host);
        MuzzleFlashBones.HideForStandaloneRender(instance, game.AssetStore.ObjectDefinitions);
        PlayFrame(instance, animation, time);
        instance.Update(TimeInterval.Zero);

        var bones = model.BoneHierarchy.Bones;
        var relative = instance.RelativeBoneTransforms;
        var meshes = new List<MeshPose>();
        for (var s = 0; s < model.SubObjects.Length; s++)
        {
            var subObject = model.SubObjects[s];
            if (subObject.RenderObject is not ModelMesh mesh || mesh.Hidden || !instance.BoneFrameVisibilities[subObject.Bone.Index])
            {
                continue;
            }

            var importedMesh = imported.SubObjects[s].RenderObject as ImportedMesh
                ?? throw new InvalidDataException($"{imported.Name}: sub-object '{subObject.FullName}' has no imported mesh.");
            var points = new Vector3[importedMesh.Vertices.Count];
            for (var v = 0; v < points.Length; v++)
            {
                var vertex = importedMesh.Vertices[v];
                points[v] = mesh.Skinned
                    ? SkinVertex(bones, relative, vertex.Position, vertex.BoneIndex0, vertex.BoneWeight0)
                        + SkinVertex(bones, relative, vertex.SecondaryPosition ?? vertex.Position, vertex.BoneIndex1, vertex.BoneWeight1)
                        + SkinVertex(bones, relative, vertex.Position, vertex.BoneIndex2, vertex.BoneWeight2)
                        + SkinVertex(bones, relative, vertex.Position, vertex.BoneIndex3, vertex.BoneWeight3)
                    : Vector3.Transform(vertex.Position, relative[subObject.Bone.Index]);
            }

            meshes.Add(new MeshPose(
                s,
                subObject.FullName,
                SageW3dProofScenario.IsEffectMesh(importedMesh),
                mesh.Skinned,
                subObject.RenderObject.BoundingBox,
                points));
        }

        return new FramePose(meshes, relative.Select(matrix => matrix.Translation).ToArray());
    }

    /// <summary>One fresh animation instance, played and advanced once to <paramref name="time"/>.</summary>
    private static void PlayFrame(ModelInstance instance, ModelAnimation animation, TimeSpan time)
    {
        var playing = instance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new SageRandom());
        playing.Play();
        playing.Update(new TimeInterval(TimeSpan.Zero, time));
    }

    private static Action<ModelInstance> ConfigureFrame(ModelAnimation animation, TimeSpan time)
    {
        return instance => PlayFrame(instance, animation, time);
    }

    private static Vector3 SkinVertex(ModelBone[] bones, Matrix4x4[] relative, Vector3 position, uint index, float weight)
    {
        return weight == 0f
            ? Vector3.Zero
            : Vector3.Transform(position, bones[index].InverseBindMatrix * relative[index]) * weight;
    }

    private static AxisAlignedBoundingBox UnionOf(IEnumerable<FramePose> poses)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        foreach (var pose in poses)
        {
            foreach (var mesh in pose.Meshes)
            {
                foreach (var point in mesh.Points)
                {
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                    any = true;
                }
            }
        }

        if (!any)
        {
            throw new InvalidDataException("No visible mesh geometry in any frame.");
        }

        return new AxisAlignedBoundingBox(min, max);
    }

    /// <summary>Skinned visible meshes whose bind-pose box misses the frustum, by sub-object index, over every frame.</summary>
    private static List<CulledMesh> FindCulled(IReadOnlyList<FramePose> poses, Matrix4x4 viewProjection, out int checkedCount)
    {
        var found = new SortedDictionary<int, CulledMesh>();
        checkedCount = 0;
        for (var f = 0; f < poses.Count; f++)
        {
            foreach (var mesh in poses[f].Meshes)
            {
                if (!mesh.Skinned)
                {
                    continue;
                }

                checkedCount++;
                if (IntersectsFrustum(mesh.Bind, viewProjection))
                {
                    continue;
                }

                found[mesh.Index] = found.TryGetValue(mesh.Index, out var previous)
                    ? previous with { Last = f, Count = previous.Count + 1 }
                    : new CulledMesh(mesh.Index, mesh.Name, f, f, 1);
            }
        }

        return found.Values.ToList();
    }

    /// <summary>
    /// Conservative box-frustum test on the view-projection (row-vector convention, depth 0..1). A box is culled only
    /// when its farthest corner lies outside one plane.
    /// </summary>
    private static bool IntersectsFrustum(AxisAlignedBoundingBox box, Matrix4x4 m)
    {
        var c0 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c1 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c2 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c3 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        Vector4[] planes = [c0 + c3, c3 - c0, c1 + c3, c3 - c1, c2, c3 - c2];
        foreach (var plane in planes)
        {
            var x = plane.X >= 0f ? box.Max.X : box.Min.X;
            var y = plane.Y >= 0f ? box.Max.Y : box.Min.Y;
            var z = plane.Z >= 0f ? box.Max.Z : box.Min.Z;
            if (plane.X * x + plane.Y * y + plane.Z * z + plane.W < 0f)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>View-projection as the capture camera sets it, with the lens near plane and a fixed far plane.</summary>
    private static Matrix4x4 FrustumViewProjection(Vector3 target, SageW3dProofScenario.LongLens lens)
    {
        var camera = lens.Camera;
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians)) * camera.Distance;
        var view = Matrix4x4.CreateLookAt(target + offset, target, Vector3.UnitZ);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(camera.FieldOfViewRadians, 1f, lens.NearPlane, FrustumFarDistance);
        return view * projection;
    }

    private static ReadFrameResult ReadFrameInfo(W3dFile file, string name)
    {
        var uncompressed = file.GetAnimations();
        var compressed = file.GetCompressedAnimations();
        if (uncompressed.Count + compressed.Count != 1)
        {
            throw new InvalidDataException($"{name}: the clip file must contain exactly one animation chunk.");
        }

        return uncompressed.Count == 1
            ? new ReadFrameResult((int)uncompressed[0].Header.NumFrames, (int)uncompressed[0].Header.FrameRate)
            : new ReadFrameResult((int)compressed[0].Header.NumFrames, (int)compressed[0].Header.FrameRate);
    }

    private static string ChannelCounts(ImportedAnimation clip)
    {
        return string.Join(", ", clip.Channels
            .GroupBy(channel => channel.ChannelType)
            .OrderBy(group => (int)group.Key)
            .Select(group => $"{group.Key} {group.Count()}"));
    }

    private static string VisibilityPivots(ImportedAnimation bound)
    {
        var pivots = bound.Channels
            .Where(channel => channel.ChannelType == ImportedAnimationChannelType.Visibility)
            .GroupBy(channel => channel.Target.BoneName)
            .Select(group => $"{group.Key} ({group.Count()} channel{(group.Count() == 1 ? string.Empty : "s")})")
            .ToList();
        return pivots.Count == 0 ? "none" : string.Join(", ", pivots);
    }

    private static List<string> TwoBoneLines(ImportedModel imported)
    {
        var lines = new List<string>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh || !mesh.IsSkinned)
            {
                continue;
            }

            var twoBone = mesh.Vertices.Count(vertex => vertex.BoneWeight1 > 0f);
            lines.Add($"  two-bone vertices {subObject.DisplayName}: {twoBone} of {mesh.Vertices.Count}");
        }

        if (lines.Count == 0)
        {
            lines.Add("  two-bone vertices: none (no skinned meshes)");
        }

        return lines;
    }

    private static float SeamDistance(IReadOnlyList<FramePose> poses)
    {
        var first = poses[0];
        var last = poses[^1];
        var max = 0f;
        foreach (var start in first.Meshes)
        {
            var end = last.Meshes.FirstOrDefault(mesh => mesh.Index == start.Index);
            if (end is null)
            {
                continue;
            }

            for (var i = 0; i < start.Points.Length; i++)
            {
                max = MathF.Max(max, Vector3.Distance(start.Points[i], end.Points[i]));
            }
        }

        return max;
    }

    private static string RootMotionLine(Model model, IReadOnlyList<FramePose> poses)
    {
        var bones = model.BoneHierarchy.Bones;
        var rootRange = TranslationRange(poses, 0);
        var children = Enumerable.Range(1, bones.Length - 1).Where(i => bones[i].Parent?.Index == 0).ToList();
        var childText = "none";
        if (children.Count > 0)
        {
            var best = children.MaxBy(child => TranslationRange(poses, child).Length());
            childText = $"{bones[best].Name} translation range {VectorText(TranslationRange(poses, best))} source units";
        }

        return $"  pivot 0 {bones[0].Name} translation range {VectorText(rootRange)} source units; largest child of pivot 0: {childText}";
    }

    private static Vector3 TranslationRange(IReadOnlyList<FramePose> poses, int bone)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var pose in poses)
        {
            var translation = pose.BoneTranslations[bone];
            min = Vector3.Min(min, translation);
            max = Vector3.Max(max, translation);
        }

        return max - min;
    }

    private static string ClipName(string key, AnimatedClipPlan entry) => $"{key}-{entry.Model}-{entry.Clip}";

    private static string FrameName(int index) => $"frame-{index:000}.png";

    private static string Source(float metres) => (metres / SageW3dProofScenario.MetersPerSourceUnit).ToString("F4", CultureInfo.InvariantCulture);

    private static string VectorText(Vector3 metres) => $"X {Source(metres.X)} Y {Source(metres.Y)} Z {Source(metres.Z)}";

    private static string Format(double value) => value.ToString("F4", CultureInfo.InvariantCulture);

    internal sealed record AnimatedClipPlan(SageGame Game, string Model, string Skeleton, string Clip, bool SideView);

    private sealed record MeshPose(int Index, string Name, bool Effect, bool Skinned, AxisAlignedBoundingBox Bind, Vector3[] Points);

    private sealed record FramePose(IReadOnlyList<MeshPose> Meshes, Vector3[] BoneTranslations);

    private sealed record CulledMesh(int Index, string Name, int First, int Last, int Count);

    private sealed record ViewPlan(string Label, string Suffix, float Orbit, float Elevation);

    private sealed record ViewResult(string Label, string FrameDirectory, int FrameCount);

    private sealed record ViewOutcome(ViewResult Result, List<string> Lines, List<string> Failures);

    private sealed record PassResult(List<string> Lines, List<string> Failures, List<ViewResult> Views);

    private sealed record ReadFrameResult(int NumFrames, int FrameRate);

    private sealed record ClipContext(
        string Name,
        Game Game,
        Model Model,
        Model MeasureModel,
        bool Effectful,
        AssetLoadContext Host,
        ModelAnimation Animation,
        IReadOnlyList<TimeSpan> Times,
        int FrameRate,
        IReadOnlyList<FramePose> Poses,
        AxisAlignedBoundingBox Union,
        IReadOnlyDictionary<int, AxisAlignedBoundingBox> BindBoxes);
}
