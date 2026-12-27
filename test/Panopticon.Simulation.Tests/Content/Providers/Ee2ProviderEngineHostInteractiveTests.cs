using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.Content.Providers;

/// <summary>
/// A6 group 3 proof (OP #1297) against the operator install: the EE2 model provider publishes the
/// maceman on the ENGINE-ONLY panopticon host (no Generals install is touched), with no error
/// diagnostics and no untextured-fallback warning, and the published unit's model renders posed
/// with its idle clip. Requires EMPIRE_EARTH_II_PATH; no EE2 asset is committed.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("SerialGameTests")]
public sealed class Ee2ProviderEngineHostInteractiveTests(ITestOutputHelper output)
{
    private const string UnitName = "HeavyInfantry1UpgradeEpoch1";

    private const int CaptureSize = 256;

    private static readonly string[] Exclusions =
    [
        "ownertype", "rps", "FootprintType", "SizeY", "mass", "popCount", "attributes", "stance",
        "Garrisonable", "Convertable", "ConvertAttack", "Cost", "UPGRADEREFS", "Attack.applyDamageTime",
        "Attack.WeaponType", "Move.angAccel",
    ];

    /// <summary>The capture profile's scale: 12 game units per tile; no model-unit scale is declared (see #1303).</summary>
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

        var directory = Path.Combine(root, "ee2-engine-host", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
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
        var idle = draw.AnimationStates.First(state =>
            state.IsIdleAnimation
            || string.Equals(state.StateName, "IDLE", StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public void MacemanPublishesWithoutErrorsOrUntexturedFallback_AndRendersItsIdlePoseOnTheEngineHost()
    {
        var userRoot = NewSandboxRoot("ee2-engine-host-user");
        var proofDirectory = ProofDirectory();
        try
        {
            using var game = CreateEngineGame(userRoot);
            using var provider = Ee2ModelProvider.Open(game, Ee2Root);

            var result = provider.Publish(MacemanRequest());

            Assert.True(
                result.Succeeded,
                $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");
            Assert.DoesNotContain(result.Diagnostics, d => d.IsError);

            // The untextured fallback keeps a material rendering without its texture; report any
            // such warning rather than hiding it.
            var untexturedFallbacks = result.Diagnostics
                .Where(d => d.Message.Contains("renders untextured", StringComparison.Ordinal))
                .ToList();
            foreach (var diagnostic in untexturedFallbacks)
            {
                output.WriteLine($"UNTEXTURED-FALLBACK WARNING: {diagnostic}");
            }

            Assert.Empty(untexturedFallbacks);

            // The unit publishes only into the ee2 source collections, with ee2 provenance.
            var store = game.AssetStore;
            var definition = store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(UnitName);
            Assert.NotNull(definition);
            Assert.Null(store.GetSourceContent(ContentSource.Generals).ObjectDefinitions.GetByName(UnitName));
            Assert.Null(store.GetSourceContent(ContentSource.Panopticon).ObjectDefinitions.GetByName(UnitName));
            Assert.Null(store.ObjectDefinitions.GetByName(UnitName));
            Assert.All(result.Published!.Ids, id => Assert.Equal("ee2", id.Source.Id));

            // The draw module references the ee2-qualified model and idle clip; both resolve.
            var draw = DrawModule(definition!);
            var modelName = ModelStateModelName(draw);
            var clipName = ModelIdleClipName(draw);
            Assert.StartsWith("ee2:", modelName, StringComparison.Ordinal);
            Assert.StartsWith("ee2:", clipName, StringComparison.Ordinal);
            var model = store.Models.GetByName(modelName);
            var clip = store.ModelAnimations.GetByName(clipName);
            Assert.NotNull(model);
            Assert.NotNull(clip);

            // Warm-ups: the first textured and first animated capture paths are unstable on first
            // execution (GltfRuntimeProofScenario). The camera frames the vertex-accurate geometry
            // bounds: authored EE2 sub-object boxes extend far beyond the visible mesh.
            var transform = Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
                * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification);
            var geometryBounds = AxisAlignedBoundingBox.Transform(
                StandaloneModelCapture.ComputeGeometryBounds(game, model!, out _),
                transform);
            var framing = new StandaloneCaptureOptions { CameraFitBounds = geometryBounds };
            var warmUpTextured = Path.Combine(proofDirectory, "warmup-textured.png");
            StandaloneModelCapture.Capture(game, model!, game.AssetStore.LoadContext, warmUpTextured, new Size(CaptureSize, CaptureSize), null, transform, framing);
            var idleSeconds = (float)clip!.Duration.TotalSeconds * 0.5f;
            var warmUpAnimated = Path.Combine(proofDirectory, "warmup-animated.png");
            StandaloneModelCapture.Capture(
                game,
                model!,
                game.AssetStore.LoadContext,
                warmUpAnimated,
                new Size(CaptureSize, CaptureSize),
                instance => PlayToTime(instance, clip, idleSeconds),
                transform,
                framing);
            output.WriteLine($"warm-ups (discarded): {warmUpTextured}, {warmUpAnimated}");

            var outputPath = Path.Combine(proofDirectory, "ee2-engine-host-maceman-idle.png");
            StandaloneModelCapture.Capture(
                game,
                model!,
                game.AssetStore.LoadContext,
                outputPath,
                new Size(CaptureSize, CaptureSize),
                instance => PlayToTime(instance, clip, idleSeconds),
                transform,
                framing);
            output.WriteLine($"ee2 maceman idle pose on the engine host: {outputPath}");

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
                $"Capture '{outputPath}' shows only background pixels; the model '{modelName}' did not render.");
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
