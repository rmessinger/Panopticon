using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Veldrid;
using Xunit;
using Xunit.Abstractions;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.Content.Providers;

/// <summary>
/// A6 group 3 proof (OP #1297) beside a Generals unit: on the GENERALS host, a resolved
/// <see cref="ContentSelection"/> (map/rules generals, models generals + ee2) loads the EE2 model
/// provider through <see cref="Game.LoadModelProviders"/>, the maceman publishes beside the native
/// AmericaInfantryRanger, and both units render posed with their idle clips in ONE scene at their
/// own scales: each source's posed height in the mixed scene equals its standalone height (the
/// maceman has no declared model scale; see #1303). Requires CNC_GENERALS_PATH and
/// EMPIRE_EARTH_II_PATH; no game asset is committed.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("SerialGameTests")]
public sealed class MixedSourceGeneralsHostInteractiveTests(ITestOutputHelper output)
{
    private const string UnitName = "HeavyInfantry1UpgradeEpoch1";
    private const string RangerName = "AmericaInfantryRanger";

    private const int CaptureWidth = 1024;
    private const int CaptureHeight = 512;
    private const int WarmUpSize = 256;

    /// <summary>Framing margin around the posed bounds union, as a fraction of its extents.</summary>
    private const float FitMargin = 0.25f;

    private static readonly string[] Exclusions =
    [
        "ownertype", "rps", "FootprintType", "SizeY", "mass", "popCount", "attributes", "stance",
        "Garrisonable", "Convertable", "ConvertAttack", "Cost", "UPGRADEREFS", "Attack.applyDamageTime",
        "Attack.WeaponType", "Move.angAccel",
    ];

    private const double GameUnitsPerSourceDistance = 12;

    private static string Ee2Root
    {
        get
        {
            return Environment.GetEnvironmentVariable("EMPIRE_EARTH_II_PATH")
                ?? throw new InvalidOperationException("Interactive test requires EMPIRE_EARTH_II_PATH pointing at an Empire Earth II install.");
        }
    }

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Directory under the env var PANOPTICON_PROOF_DIR when set, else a temp directory.</summary>
    private static string ProofDirectory()
    {
        var root = Environment.GetEnvironmentVariable("PANOPTICON_PROOF_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Path.GetTempPath(), "opencode", "proofs");
        }

        var directory = Path.Combine(root, "mixed-source-generals-host", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static Ee2PublishRequest MacemanRequest() => new(
        UnitTypes: ["HeavyInfantry1"],
        RowKeys: [],
        DdfPaths: ["db/Units/human.ddf", "db/Units/heavy_infantry1.ddf"],
        Epoch: 1,
        Region: "we",
        ExcludedMechanics: Exclusions,
        RpsDamageTypes: new Dictionary<string, string>(),
        DamageEffects: new Dictionary<string, string>(),
        ImpactEffectDamageTypes: new Dictionary<string, string>(),
        GameUnitsPerSourceDistance: GameUnitsPerSourceDistance,
        GameUnitsPerSourceModelUnit: null);

    private static W3dModelDrawModuleData DrawModule(ObjectDefinition definition)
    {
        return definition.Draws.Values
            .Select(container => container.Data)
            .OfType<W3dModelDrawModuleData>()
            .Single();
    }

    private static string ModelStateModelName(W3dModelDrawModuleData draw)
    {
        return draw.ConditionStates
            .Where(state => !string.IsNullOrEmpty(state.Model?.Name))
            .Select(state => state.Model!.Name)
            .First();
    }

    private static string ModelIdleClipName(W3dModelDrawModuleData draw)
    {
        // Imported (typed) draws flag the idle state; native Generals draws bind idle clips to the
        // unflagged default condition state's animations.
        var idle = draw.AnimationStates.FirstOrDefault(state => state.IsIdleAnimation)
            ?? draw.AnimationStates.FirstOrDefault(state =>
                state.ConditionFlags.Count > 0
                && !state.ConditionFlags[0].AnyBitSet
                && state.Animations.Any(animation => !string.IsNullOrEmpty(animation.Animation?.Name)))
            ?? draw.AnimationStates.FirstOrDefault(state =>
                state.Animations.Any(animation => !string.IsNullOrEmpty(animation.Animation?.Name)))
            ?? throw new InvalidOperationException("The draw module binds no idle clip.");
        return idle.Animations
            .Select(animation => animation.Animation)
            .First(reference => !string.IsNullOrEmpty(reference?.Name))
            .Name;
    }

    private static void PlayToTime(ModelInstance instance, ModelAnimation animation, float seconds)
    {
        var animationInstance = instance.CreateAnimationInstance(
            animation,
            AnimationMode.Once,
            AnimationFlags.StartFrameFirst,
            gameObject: null!,
            random: new ConstantRandom());

        animationInstance.Play();

        const int steps = 8;
        var delta = TimeSpan.FromSeconds(seconds / steps);
        for (var i = 0; i < steps; i++)
        {
            animationInstance.Update(new TimeInterval(TimeSpan.Zero, delta));
        }
    }

    private static float IdleSeconds(ModelAnimation clip)
    {
        return (float)(clip.Duration.TotalSeconds * 0.5f);
    }

    /// <summary>
    /// Posed world-space vertex bounds of one subject at the given world matrix: skinned meshes
    /// through the bone palette (inverse bind x posed relative transform), rigid meshes through
    /// their bone's posed absolute transform. FX and hidden sub-objects are excluded, matching the
    /// measurement convention of the M3 reference tests. The foot depth is the lowest Y among the
    /// vertices in the bottom Z band.
    /// </summary>
    private static (AxisAlignedBoundingBox Bounds, float FootDepth) MeasurePose(
        Game game,
        Model model,
        ModelAnimation? clip,
        float seconds,
        Matrix4x4 worldMatrix)
    {
        using var instance = model.CreateInstance(game.AssetStore.LoadContext);
        MuzzleFlashBones.HideForStandaloneRender(instance, game.AssetStore.ObjectDefinitions);
        if (clip is not null)
        {
            PlayToTime(instance, clip, seconds);
        }

        instance.Update(TimeInterval.Zero);

        var device = game.GraphicsDevice;
        var bones = model.BoneHierarchy.Bones;
        var points = new List<Vector3>();
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject.Hidden
                || subObject.RenderObject is not ModelMesh mesh
                || subObject.FullName.Contains("FX", StringComparison.OrdinalIgnoreCase)
                || subObject.Name.Contains("FX", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var staging = device.ResourceFactory.CreateBuffer(
                new BufferDescription(mesh.VertexBuffer.SizeInBytes, BufferUsage.Staging));
            using var commands = device.ResourceFactory.CreateCommandList();
            commands.Begin();
            commands.CopyBuffer(mesh.VertexBuffer, 0, staging, 0, mesh.VertexBuffer.SizeInBytes);
            commands.End();
            device.SubmitCommands(commands);
            device.WaitForIdle();
            var vertices = device.Map<MeshShaderResources.MeshVertex.Basic>(staging, MapMode.Read);
            try
            {
                if (mesh.Skinned)
                {
                    for (uint v = 0; v < vertices.Count; v++)
                    {
                        var vertex = vertices[v];
                        var skinned =
                            Skin(vertex.Position0, vertex.BoneIndex0, vertex.BoneWeight0)
                            + Skin(vertex.Position1, vertex.BoneIndex1, vertex.BoneWeight1)
                            + Skin(vertex.Position0, vertex.BoneIndex2, vertex.BoneWeight2)
                            + Skin(vertex.Position0, vertex.BoneIndex3, vertex.BoneWeight3);
                        points.Add(Vector3.Transform(skinned, worldMatrix));
                    }
                }
                else
                {
                    var boneWorld = instance.RelativeBoneTransforms[subObject.Bone.Index] * worldMatrix;
                    for (uint v = 0; v < vertices.Count; v++)
                    {
                        points.Add(Vector3.Transform(vertices[v].Position0, boneWorld));
                    }
                }
            }
            finally
            {
                device.Unmap(staging);
            }
        }

        var bounds = AxisAlignedBoundingBox.CreateFromPoints(points);
        var footBand = (bounds.Max.Z - bounds.Min.Z) * 0.01f;
        var footDepth = float.PositiveInfinity;
        foreach (var point in points)
        {
            if (point.Z <= bounds.Min.Z + footBand)
            {
                footDepth = MathF.Min(footDepth, point.Y);
            }
        }

        return (bounds, footDepth);

        Vector3 Skin(Vector3 position, uint index, float weight)
        {
            return weight == 0f ? Vector3.Zero
                : Vector3.Transform(position, bones[index].InverseBindMatrix * instance.RelativeBoneTransforms[index]) * weight;
        }
    }

    /// <summary>Idle-pose and rest heights of a store model, both at identity world transform.</summary>
    private static (double RestHeight, double IdleHeight) PosedHeights(Game game, Model model, ModelAnimation? clip)
    {
        var rest = MeasurePose(game, model, null, 0f, Matrix4x4.Identity).Bounds;
        var idle = clip is null
            ? rest
            : MeasurePose(game, model, clip, IdleSeconds(clip), Matrix4x4.Identity).Bounds;
        return (rest.Max.Z - rest.Min.Z, idle.Max.Z - idle.Min.Z);
    }

    private static Game CreateEngineGame(string userRoot)
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => PanopticonEngineContent.CreateFileSystem());

        return new Game(
            installation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    [Fact]
    public void Ee2MacemanPublishesAndRendersBesideAmericaInfantryRangerOnTheGeneralsHost()
    {
        var generalsPath = Environment.GetEnvironmentVariable("CNC_GENERALS_PATH");
        Assert.False(
            string.IsNullOrWhiteSpace(generalsPath),
            "Unmet prerequisite: CNC_GENERALS_PATH must point at a Command & Conquer Generals install.");

        var proofDirectory = ProofDirectory();

        // ---- Standalone EE2: only ee2 content on the engine-only host -----------------------------
        double macemanStandaloneRest;
        double macemanStandaloneIdle;
        var userRootEe2 = NewSandboxRoot("mixed-source-ee2-standalone-user");
        try
        {
            using var engineGame = CreateEngineGame(userRootEe2);
            using var provider = Ee2ModelProvider.Open(engineGame, Ee2Root);
            var result = provider.Publish(MacemanRequest());
            Assert.True(
                result.Succeeded,
                $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");
            Assert.DoesNotContain(result.Diagnostics, d => d.IsError);
            Assert.All(result.Published!.Ids, id => Assert.Equal("ee2", id.Source.Id));

            var engineStore = engineGame.AssetStore;
            var definition = engineStore.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(UnitName);
            Assert.NotNull(definition);
            Assert.Null(engineStore.ObjectDefinitions.GetByName(UnitName));

            var macemanModelName = ModelStateModelName(DrawModule(definition!));
            var macemanModel = engineStore.Models.GetByName(macemanModelName);
            var macemanClip = engineStore.ModelAnimations.GetByName(ModelIdleClipName(DrawModule(definition!)));
            Assert.NotNull(macemanModel);
            Assert.NotNull(macemanClip);

            (macemanStandaloneRest, macemanStandaloneIdle) = PosedHeights(engineGame, macemanModel!, macemanClip);
            output.WriteLine($"maceman standalone (engine-only host, ee2 only): rest {macemanStandaloneRest:0.000}, idle {macemanStandaloneIdle:0.000}");
        }
        finally
        {
            Directory.Delete(userRootEe2, recursive: true);
        }

        // ---- Mixed scene on the Generals host -----------------------------------------------------
        var selection = new ContentSelection(
            mapProvider: ContentSource.Generals,
            modelProviders: [ContentSource.Generals, ContentSource.Ee2],
            rulesHost: ContentSource.Generals);
        var discovery = InstallationDiscovery.CreateDefault(ContentProviderCatalog.All);
        var resolution = new ContentSelectionResolver(discovery, ContentProviderCatalog.All).Resolve(selection);
        Assert.True(
            resolution.Succeeded,
            string.Join("\n", resolution.Failures.Select(failure => failure.ToString())));

        var userRoot = NewSandboxRoot("mixed-source-generals-host-user");
        try
        {
            using var game = new Game(
                resolution.RulesHostInstallation!,
                null,
                new Configuration { NoAudio = true, UserDataRootPath = userRoot },
                null);
            var store = game.AssetStore;

            // Boot import: the Generals INI units live in the generals source, and the Ranger's
            // authored record is evidence of what the INI holds.
            var bootImport = game.ContentManager.UnitImport;
            Assert.NotNull(bootImport);
            Assert.True(
                bootImport!.Succeeded,
                string.Join("\n", bootImport.Errors.Select(error => error.ToString())));
            var rangerRecord = bootImport.Set.Records.OfType<UnitRecord>()
                .Single(record => record.Id.Name == RangerName);

            // Ranger standalone height, measured BEFORE any foreign provider is loaded.
            var rangerDefinition = store.ObjectDefinitions.GetByName(RangerName);
            Assert.NotNull(rangerDefinition);
            var rangerDraw = DrawModule(rangerDefinition!);
            var rangerModelName = ModelStateModelName(rangerDraw);
            var rangerClipName = ModelIdleClipName(rangerDraw);
            var rangerModel = store.Models.GetByName(rangerModelName);
            var rangerClip = store.ModelAnimations.GetByName(rangerClipName);
            Assert.NotNull(rangerModel);
            Assert.NotNull(rangerClip);
            output.WriteLine($"Ranger bindings: model '{rangerModelName}', idle clip '{rangerClipName}'");
            var (rangerStandaloneRest, rangerStandaloneIdle) = PosedHeights(game, rangerModel!, rangerClip);
            output.WriteLine($"ranger standalone (generals host, before providers): rest {rangerStandaloneRest:0.000}, idle {rangerStandaloneIdle:0.000}");

            // The ee2 provider opens through the game; the rules host's own content is skipped.
            var loaded = game.LoadModelProviders(resolution.ModelProviders);
            var provider = Assert.IsAssignableFrom<Ee2ModelProvider>(
                loaded.Single(loadedProvider => loadedProvider.Source == ContentSource.Ee2));
            var result = provider.Publish(MacemanRequest());

            Assert.True(
                result.Succeeded,
                $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");
            Assert.DoesNotContain(result.Diagnostics, d => d.IsError);

            // Provenance: the Ranger is a generals INI record, the maceman only ee2.
            Assert.Equal("generals", rangerRecord.Id.Source.Id);
            Assert.Equal("generals", rangerRecord.Provenance.SourceId);
            Assert.All(result.Published!.Ids, id => Assert.Equal("ee2", id.Source.Id));

            // Scale (generals): the Ranger's authored VisionRange is INI legacy feet; the
            // established calibration (0.3048 m per foot) converts it, and the boot report's
            // record agrees with the live definition.
            var rangerAuthoredFeet = rangerRecord.VisionRange.Value.Value;
            Assert.Equal(
                rangerAuthoredFeet * UnitConversionPolicy.GeneralsFeetToMeters,
                rangerDefinition!.VisionRange * UnitConversionPolicy.GeneralsFeetToMeters,
                3);

            // Scale (ee2): the publish conversion converts the authored LOS at the declared tile
            // scale by similarity (12 * 0.3048 meters per source distance).
            var visionConversion = Assert.Single(result.Conversions, conversion => conversion.Field == "VisionRange");
            Assert.Equal(5 * GameUnitsPerSourceDistance * UnitConversionPolicy.GeneralsFeetToMeters, visionConversion.Runtime, 3);
            Assert.Equal("meters", visionConversion.RuntimeUnit);

            // Isolation: neither unit is visible in the other source's collections. The maceman
            // lives only in the ee2 scope (never in the root collections the boot import used);
            // the Ranger lives only in the root collections (never in the ee2 scope).
            Assert.NotNull(store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(UnitName));
            Assert.Null(store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(RangerName));
            Assert.Null(store.GetSourceContent(ContentSource.Generals).ObjectDefinitions.GetByName(UnitName));
            Assert.Null(store.ObjectDefinitions.GetByName(UnitName));

            // Maceman bindings: the ee2 draw module references the ee2-qualified model and idle clip.
            var macemanDefinition = store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(UnitName);
            var macemanDraw = DrawModule(macemanDefinition!);
            var macemanModelName = ModelStateModelName(macemanDraw);
            var macemanClipName = ModelIdleClipName(macemanDraw);
            var macemanModel = store.Models.GetByName(macemanModelName);
            var macemanClip = store.ModelAnimations.GetByName(macemanClipName);
            Assert.NotNull(macemanModel);
            Assert.NotNull(macemanClip);
            output.WriteLine($"Maceman bindings: model '{macemanModelName}', idle clip '{macemanClipName}'");

            // Each source keeps its own scale: the posed height of each unit in the mixed scene
            // equals its standalone height, measured in a separate game per source.
            var (macemanMixedRest, macemanMixedIdle) = PosedHeights(game, macemanModel!, macemanClip);
            var (rangerMixedRest, rangerMixedIdle) = PosedHeights(game, rangerModel!, rangerClip);
            output.WriteLine($"maceman mixed-scene heights: rest {macemanMixedRest:0.000}, idle {macemanMixedIdle:0.000}");
            output.WriteLine($"ranger mixed-scene heights: rest {rangerMixedRest:0.000}, idle {rangerMixedIdle:0.000}");
            Assert.Equal(macemanStandaloneRest, macemanMixedRest, 3);
            Assert.Equal(macemanStandaloneIdle, macemanMixedIdle, 3);
            Assert.Equal(rangerStandaloneRest, rangerMixedRest, 3);
            Assert.Equal(rangerStandaloneIdle, rangerMixedIdle, 3);

            // Warm-ups: the first textured and first animated capture paths are unstable on first
            // execution (GltfRuntimeProofScenario).
            var transform = Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
                * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification);
            var warmUpTextured = Path.Combine(proofDirectory, "warmup-textured.png");
            StandaloneModelCapture.Capture(game, rangerModel!, game.AssetStore.LoadContext, warmUpTextured, new Size(WarmUpSize, WarmUpSize), null, transform);
            var warmUpAnimated = Path.Combine(proofDirectory, "warmup-animated.png");
            StandaloneModelCapture.Capture(
                game,
                rangerModel!,
                game.AssetStore.LoadContext,
                warmUpAnimated,
                new Size(WarmUpSize, WarmUpSize),
                instance => PlayToTime(instance, rangerClip!, IdleSeconds(rangerClip!)),
                transform);
            output.WriteLine($"warm-ups (discarded): {warmUpTextured}, {warmUpAnimated}");

            // Side by side in ONE scene: both units posed with their idle clips, grounded and
            // framed from the POSED bounds with a margin; no per-unit scaling anywhere.
            var (macemanPose, macemanFootDepth) = MeasurePose(game, macemanModel!, macemanClip, IdleSeconds(macemanClip!), Matrix4x4.Identity);
            var (rangerPose, rangerFootDepth) = MeasurePose(game, rangerModel!, rangerClip, IdleSeconds(rangerClip!), Matrix4x4.Identity);
            var gap = MathF.Max(macemanPose.Max.X - macemanPose.Min.X, rangerPose.Max.X - rangerPose.Min.X) * 0.3f;
            var rangerWorld = StandaloneModelCapture.GroundTransform(rangerPose, 1f, (rangerPose.Max.X - rangerPose.Min.X + gap) / 2f);
            var macemanWorld = StandaloneModelCapture.GroundTransform(macemanPose, 1f, -(macemanPose.Max.X - macemanPose.Min.X + gap) / 2f);
            rangerWorld.Translation += new Vector3(0, rangerPose.GetCenter().Y - rangerFootDepth, 0);
            macemanWorld.Translation += new Vector3(0, macemanPose.GetCenter().Y - macemanFootDepth, 0);
            var fitBounds = AxisAlignedBoundingBox.CreateMerged(
                AxisAlignedBoundingBox.Transform(macemanPose, macemanWorld),
                AxisAlignedBoundingBox.Transform(rangerPose, rangerWorld));
            var margin = (fitBounds.Max - fitBounds.Min) * FitMargin;
            fitBounds = new AxisAlignedBoundingBox(fitBounds.Min - margin, fitBounds.Max + margin);

            // Both units must sit at a similar camera distance: the arcball camera parks at the
            // union centre behind it (yaw 0, pitch -30 degrees, zoom 1).
            var (target, distance) = StandaloneModelCapture.FitCamera(fitBounds);
            var cameraPosition = Vector3.Transform(-Vector3.UnitY, QuaternionUtility.CreateFromYawPitchRoll_ZUp(0f, -MathF.PI / 6f, 0f))
                * distance + target;
            var macemanCentre = AxisAlignedBoundingBox.Transform(macemanPose, macemanWorld).GetCenter();
            var rangerCentre = AxisAlignedBoundingBox.Transform(rangerPose, rangerWorld).GetCenter();
            var macemanDistance = Vector3.Distance(cameraPosition, macemanCentre);
            var rangerDistance = Vector3.Distance(cameraPosition, rangerCentre);
            output.WriteLine($"mixed scene camera distance {distance:0.000}; maceman bounds centre {macemanDistance:0.000}, ranger bounds centre {rangerDistance:0.000}");
            Assert.True(
                Math.Abs(macemanDistance - rangerDistance) / MathF.Max(macemanDistance, rangerDistance) <= 0.05f,
                $"Camera distances differ too much: maceman {macemanDistance:0.000}, ranger {rangerDistance:0.000}.");

            var outputPath = Path.Combine(proofDirectory, "mixed-source-ee2-maceman-and-generals-ranger.png");
            StandaloneModelCapture.Capture(
                game,
                [
                    (macemanModel!, macemanWorld, (Action<ModelInstance>?)(instance => PlayToTime(instance, macemanClip!, IdleSeconds(macemanClip!)))),
                    (rangerModel!, rangerWorld, instance => PlayToTime(instance, rangerClip!, IdleSeconds(rangerClip!))),
                ],
                game.AssetStore.LoadContext,
                outputPath,
                new Size(CaptureWidth, CaptureHeight),
                new StandaloneCaptureOptions { CameraFitBounds = fitBounds });
            output.WriteLine($"mixed-source side-by-side render: {outputPath}");

            Assert.True(File.Exists(outputPath));
            using var image = Image.Load<Rgba32>(outputPath);
            var background = image[0, 0];
            var nonBackground = 0;
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var pixel = image[x, y];
                    if (Math.Abs(pixel.R - background.R) > 3
                        || Math.Abs(pixel.G - background.G) > 3
                        || Math.Abs(pixel.B - background.B) > 3)
                    {
                        nonBackground++;
                    }
                }
            }

            Assert.True(
                nonBackground > 8,
                $"Capture '{outputPath}' shows only background pixels; neither unit rendered.");
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private sealed class ConstantRandom : IRandom
    {
        public uint Seed => 0;

        public void Initialize(uint seed)
        {
        }

        public int Next(int lo, int hi) => lo;

        public float NextSingle(float lo, float hi) => lo;
    }
}
