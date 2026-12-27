using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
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
/// A6 group 3 proof (OP #1297): the committed glTF fixtures load and render as foreign unit
/// visuals on the engine-only panopticon host, with no installation at all. Each fixture
/// publishes through the shared unit-content pipeline with <see cref="ImportedVisualInstaller"/>,
/// the published draw module references source-qualified model and clip names that resolve from
/// the store, and the renders come from the store-resolved assets.
/// </summary>
[Collection("SerialGameTests")]
public sealed class GltfFixtureUnitProofTests(ITestOutputHelper output)
{
    private const string TexturedModelKey = "pbr-materials.gltf";
    private const string AnimatedModelKey = "animated-skin.glb";
    private const string AnimatedClipKey = "animated-skin.glb#animation=0";

    private const string TexturedUnitName = "TexturedSoldier";
    private const string AnimatedUnitName = "AnimatedSoldier";

    private const int CaptureSize = 256;

    private static readonly ContentSource Source = new("gltfproof", caseSensitiveNames: true);

    private static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Content", "Importing", "Gltf", "Fixtures");

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Directory under the env var PANOPTICON_PROOF_DIR when set, else a temp directory.</summary>
    private static string ProofDirectory(string name)
    {
        var root = Environment.GetEnvironmentVariable("PANOPTICON_PROOF_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Path.GetTempPath(), "opencode", "proofs");
        }

        var directory = Path.Combine(root, name, Guid.NewGuid().ToString("N"));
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

    private static Matrix4x4 CaptureTransform()
    {
        return Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
            * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification);
    }

    private static UnitContentSet VisualSet(string unitName, string modelKey, string idleClipKey)
    {
        var provenance = new Provenance(Source.Id, "fixture.ini", 1);
        var visualId = new ContentId(Source, ContentKind.VisualState, $"{unitName}Art");
        var unitId = new ContentId(Source, ContentKind.Unit, unitName);
        var clips = VisualStateRecord.RequiredStates.ToDictionary(
            state => state,
            _ => Authored.Of(idleClipKey));
        var visual = new VisualStateRecord(visualId, provenance)
        {
            ModelKey = Authored.Of(modelKey),
            StateAnimations = clips,
        };
        var unit = new UnitRecord(unitId, provenance)
        {
            MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)),
            Visual = Authored.Of(visualId),
        };
        return new UnitContentSet(Source, [unit, visual], [unitId]);
    }

    private static PublishedUnitContent Publish(Game game, UnitContentSet set)
    {
        var store = game.AssetStore;
        var publisher = new UnitContentPublisher(store);
        var files = new DiskFileSystem(FixtureRoot);
        var installer = new ImportedVisualInstaller(
            new GltfModelImporter(GltfImportOptions.Default),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(files, language: null),
            store.LoadContext);

        var resolution = UnitImportResolution.Resolve(set, UnitCapabilityRegistry.CreateDefault());
        Assert.True(resolution.Succeeded, string.Join("\n", resolution.Diagnostics.Where(d => d.IsError)));
        var content = UnitRuntimeMaterializer.Materialize(
            resolution,
            new UnitMaterializationContext(new UnitConversionPolicy(SageGame.CncGenerals), publisher.Lookup, visualStore: store));

        var result = publisher.Publish(content, installer);
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        return result.Published!;
    }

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

    private static string Capture(
        Game game,
        Model model,
        string directory,
        string fileName,
        Action<ModelInstance>? configureInstance = null)
    {
        var outputPath = Path.Combine(directory, fileName);
        StandaloneModelCapture.Capture(
            game,
            model,
            game.AssetStore.LoadContext,
            outputPath,
            new Size(CaptureSize, CaptureSize),
            configureInstance,
            CaptureTransform());
        return outputPath;
    }

    private static int DistinctColourCount(string path)
    {
        using var image = Image.Load<Rgba32>(path);
        var colours = new HashSet<Rgba32>();
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                colours.Add(image[x, y]);
            }
        }

        return colours.Count;
    }

    /// <summary>Count of pixels whose channels differ by more than the tolerance in either image.</summary>
    private static int DifferingPixels(string leftPath, string rightPath, byte tolerance = 8)
    {
        using var left = Image.Load<Rgba32>(leftPath);
        using var right = Image.Load<Rgba32>(rightPath);
        Assert.Equal(left.Width, right.Width);
        Assert.Equal(left.Height, right.Height);

        var differing = 0;
        for (var y = 0; y < left.Height; y++)
        {
            for (var x = 0; x < left.Width; x++)
            {
                var a = left[x, y];
                var b = right[x, y];
                if (Math.Abs(a.R - b.R) > tolerance
                    || Math.Abs(a.G - b.G) > tolerance
                    || Math.Abs(a.B - b.B) > tolerance)
                {
                    differing++;
                }
            }
        }

        return differing;
    }

    [GraphicsFact]
    public void TexturedFixtureUnit_PublishesStoreResolvableDrawReferences_AndRendersWithBoundBaseColour()
    {
        var userRoot = NewSandboxRoot("gltf-unit-proof-user");
        var proofDirectory = ProofDirectory("gltf-unit-textured");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var store = game.AssetStore;

            var published = Publish(game, VisualSet(TexturedUnitName, TexturedModelKey, AnimatedClipKey));

            // Provenance: every published id belongs to the fixture source.
            Assert.All(published.Ids, id => Assert.Equal(Source, id.Source));

            // The draw module references the source-qualified model, and it resolves from the store.
            var definition = store.GetSourceContent(Source).ObjectDefinitions.GetByName(TexturedUnitName);
            Assert.NotNull(definition);
            var draw = DrawModule(definition!);
            var modelRuntimeName = $"{Source.Id}:{TexturedModelKey}";
            Assert.Equal(modelRuntimeName, ModelStateModelName(draw));
            var storeModel = store.Models.GetByName(modelRuntimeName);
            Assert.NotNull(storeModel);

            // The committed fixture's material binds a base-colour texture (external virtual path).
            var imported = new GltfModelImporter(GltfImportOptions.Default)
                .ImportModel(TexturedModelKey, new AssetImportContext(new DiskFileSystem(FixtureRoot), language: null))
                ?? throw new InvalidOperationException($"Fixture import returned null: {TexturedModelKey}");
            var material = Assert.Single(((ImportedMesh)imported.SubObjects[0].RenderObject).Materials);
            Assert.NotNull(material.PbrMetallicRoughness!.BaseColorTexture);

            // Warm-up frame: the first textured pipeline execution after device creation is unstable.
            var warmUp = Capture(game, storeModel!, proofDirectory, "warmup.png");
            output.WriteLine($"warm-up (discarded): {warmUp}");

            var outputPath = Capture(game, storeModel!, proofDirectory, "gltf-unit-textured.png");
            output.WriteLine($"textured unit render: {outputPath}");

            Assert.True(File.Exists(outputPath));
            Assert.True(DistinctColourCount(outputPath) > 1, $"Capture '{outputPath}' is one flat colour.");
        }
        finally
        {
            // The proof directory is kept: the asserted PNGs are evidence for the report.
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void AnimatedFixtureUnit_BindsClipToVisualState_AndRendersTwoDifferingStorePosedTimes()
    {
        var userRoot = NewSandboxRoot("gltf-unit-proof-animated-user");
        var proofDirectory = ProofDirectory("gltf-unit-animated");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var store = game.AssetStore;

            Publish(game, VisualSet(AnimatedUnitName, AnimatedModelKey, AnimatedClipKey));

            // The draw module references the source-qualified model and clip; both resolve from the store.
            var definition = store.GetSourceContent(Source).ObjectDefinitions.GetByName(AnimatedUnitName);
            Assert.NotNull(definition);
            var draw = DrawModule(definition!);
            var modelRuntimeName = $"{Source.Id}:{AnimatedModelKey}";
            var clipRuntimeName = $"{Source.Id}:{AnimatedClipKey}";
            Assert.Equal(modelRuntimeName, ModelStateModelName(draw));
            Assert.Equal(clipRuntimeName, ModelIdleClipName(draw));
            var storeModel = store.Models.GetByName(modelRuntimeName);
            var storeClip = store.ModelAnimations.GetByName(clipRuntimeName);
            Assert.NotNull(storeModel);
            Assert.NotNull(storeClip);

            // Warm-ups: the first textured and first animated capture paths absorb engine-global
            // instability, mirroring GltfRuntimeProofScenario.
            var warmUpTextured = Capture(game, storeModel!, proofDirectory, "warmup-textured.png");
            var warmUpAnimated = Capture(
                game,
                storeModel!,
                proofDirectory,
                "warmup-animated.png",
                instance => PlayToTime(instance, storeClip!, 0f));
            output.WriteLine($"warm-ups (discarded): {warmUpTextured}, {warmUpAnimated}");

            var firstPath = Capture(
                game,
                storeModel!,
                proofDirectory,
                "gltf-unit-animated-t0.png",
                instance => PlayToTime(instance, storeClip!, 0f));
            var secondPath = Capture(
                game,
                storeModel!,
                proofDirectory,
                "gltf-unit-animated-t05.png",
                instance => PlayToTime(instance, storeClip!, 0.5f));
            output.WriteLine($"animated unit render at t=0: {firstPath}");
            output.WriteLine($"animated unit render at t=0.5: {secondPath}");

            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));

            // The two animation times produce different frames.
            var differing = DifferingPixels(firstPath, secondPath);
            Assert.True(
                differing > 16,
                $"Animated captures '{firstPath}' and '{secondPath}' differ in only {differing} pixels.");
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
