using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Ee2;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Data.Nif;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.Content.Providers;

/// <summary>
/// A6 group 3 proof (OP #1297): the synthetic EE2 unit (the same source Ee2ModelProviderTests
/// publishes) also RENDERS on the engine-only panopticon host: the published ee2 model resolves
/// from the store and captures to a PNG with non-background pixels.
/// </summary>
[Collection("SerialGameTests")]
public sealed class Ee2SyntheticRenderProofTests(ITestOutputHelper output)
{
    private const string ModelKey = "lhi1_maceman_we";

    private const int CaptureSize = 256;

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

        var directory = Path.Combine(root, "ee2-synthetic-render", Guid.NewGuid().ToString("N"));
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

    /// <summary>A static model: one root node, one textured triangle shape. Names hull.tga, which no source supplies.</summary>
    private static byte[] StaticModelBytes()
    {
        var builder = new NifTestDataBuilder();
        var nodeType = builder.AddBlockType("NiNode");
        var shapeType = builder.AddBlockType("NiTriShape");
        var dataType = builder.AddBlockType("NiTriShapeData");
        var materialType = builder.AddBlockType("NiMaterialProperty");
        var textureType = builder.AddBlockType("NiTexturingProperty");
        var sourceTextureType = builder.AddBlockType("NiSourceTexture");
        var zBufferType = builder.AddBlockType("NiZBufferProperty");

        builder.AddBlock(nodeType, NifTestBlocks.Node(name: "root", children: [4]));
        builder.AddBlock(zBufferType, NifTestProperties.ZBuffer(flags: 3, function: 3));
        builder.AddBlock(materialType, NifTestProperties.Material(
            diffuse: (0.4f, 0.5f, 0.6f), specular: (0.25f, 0.25f, 0.25f)));
        builder.AddBlock(textureType, NifTestProperties.Texturing(baseSlot: (6, 3, 2, 0, 0, -100)));
        builder.AddBlock(shapeType, NifTestGeometry.Shape(
            name: "hull",
            data: 5,
            properties: [2, 3, 1]));
        builder.AddBlock(dataType, NifTestGeometry.GeometryData(
            numVertices: 4,
            vertices: [(0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1)],
            normals: [(0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1)],
            boundCenter: (0.5f, 0.5f, 0.5f),
            boundRadius: 1.0f,
            triangles: [(0, 1, 2), (0, 2, 3)]));
        builder.AddBlock(sourceTextureType, NifTestProperties.SourceTexture(fileName: "hull.tga"));
        builder.AddTrailing(NifTestBlocks.Footer());
        return builder.Build();
    }

    private static MemoryFileSystem Database()
    {
        const string humanDdf =
            """
            UnitType LandMammal
            {
                properties {
                    moveType = kUnitMoveType_Foot
                    SizeX = 0.125
                    hitpoints = 50
                    rps = LandNonCombat
                }
                abilities [ LOS { range = 5 } ]
            }
            UnitType Human
            {
                parent = LandMammal
                abilities [ Move {speed = 1.15; angSpeed = 720} Garrisonable { garrisonTypes = [ Tower ] } ]
                icon = icon_unit_default_human
            }
            UnitModel BaseHuman
            {
                ChildNames = [ TheHealthBar ]
                DefaultState = Idle
            }
            """;

        const string macemanDdf =
            """
            UnitType HeavyInfantry1
            {
                parent = Human
                properties { rps = HeavyInfantry SizeX = 0.125 }
                abilities = [
                    Attack { range = 0.2; reloadTime = 1.5; applyDamageTime = 0.5; damage = 0 }
                    LOS { range = 0 }
                    Move {speed = 1.7250; angSpeed = 720}
                ]
            }
            UnitModel HeavyInfantry1_01
            {
                Parent = BaseHuman
                DefaultModel = lhi1_maceman.nif
                States = [
                    { StateName = Idle AnimName = sh_maceman_idle01.KF }
                    { StateName = Walk AnimName = sh_maceman_walk01.KF }
                    { StateName = Attack1 AnimName = sh_maceman_attack01.KF }
                    { StateName = Death AnimName = sh_maceman_death01.KF }
                ]
            }
            """;

        const string unitTable =
            """"
            // UPGRADE,UNIT,TYPE,EPOCH,HP,LOS,DAMAGE,RANGE,RELOAD,BUILDTIME,FOOD,WOOD,STONE,GOLD,TIN,DISPLAYNAME,VISUAL,CIV
            HeavyInfantry1UpgradeEpoch1,HeavyInfantry1,"""Unit""",1,75,5,5,0.8,1.5,37,35,0,0,15,10,Maceman,HeavyInfantry1_01,All
            """";

        const string combatCsv =
            """"
            // ROWS ARE DEFENDERS,,COLUMNS ARE ATTACKERS,,,,,,
            //,Null,Heavy_Infantry
            Null,0,0
            Light_Infantry,0,100
            Helicopter,0,100
            """";

        var db = new MemoryFileSystem();
        db.AddFile("db/Units/human.ddf", humanDdf);
        db.AddFile("db/Units/heavy_infantry1.ddf", macemanDdf);
        db.AddFile(Ee2SourceFiles.CombatTablePath, combatCsv);
        db.AddFile(Ee2SourceFiles.DefaultUnitTablePath, unitTable);
        return db;
    }

    private static MemoryFileSystem Graphics()
    {
        var graphics = new MemoryFileSystem();
        graphics.AddFile($"cache/nifcache/{ModelKey}.nifcache", StaticModelBytes());
        foreach (var clip in new[] { "idle01", "walk01", "attack01", "death01" })
        {
            graphics.AddFile($"Graphics/Humans/sh_maceman_{clip}.kf", ClipBytes());
        }

        return graphics;
    }

    /// <summary>A clip with one rotation channel on the model's root node.</summary>
    private static byte[] ClipBytes()
    {
        var data = NifTestKeyframe.KeyframeData(quaternionRotationKeys: [(0.0f, 1.0f, 0.0f, 0.0f, 0.0f)]);

        var builder = new NifTestDataBuilder();
        var sequenceType = builder.AddBlockType("NiControllerSequence");
        var textKeyType = builder.AddBlockType("NiTextKeyExtraData");
        var controllerType = builder.AddBlockType("NiKeyframeController");
        var dataType = builder.AddBlockType("NiKeyframeData");

        builder.AddBlock(sequenceType, NifTestKeyframe.ControllerSequence("clip", "ROOT", 1, ("root", 2)));
        builder.AddBlock(textKeyType, NifTestKeyframe.TextKeyExtraData("", (0.0f, "start"), (2.0f, "end")));
        builder.AddBlock(controllerType, NifTestKeyframe.KeyframeController(data: 3, flags: 0x2C, stopTime: 2.0f));
        builder.AddBlock(dataType, data);
        builder.AddTrailing(NifTestBlocks.Footer());
        return builder.Build();
    }

    private static Ee2PublishRequest Request() => new(
        UnitTypes: ["HeavyInfantry1"],
        RowKeys: [],
        DdfPaths: ["db/Units/human.ddf", "db/Units/heavy_infantry1.ddf"],
        Epoch: 1,
        Region: "we",
        ExcludedMechanics: ["rps", "Garrisonable", "Attack.applyDamageTime", "Cost"],
        RpsDamageTypes: new Dictionary<string, string>(),
        DamageEffects: new Dictionary<string, string>(),
        ImpactEffectDamageTypes: new Dictionary<string, string>(),
        GameUnitsPerSourceDistance: 12,
        GameUnitsPerSourceModelUnit: null);

    [GraphicsFact]
    public void SyntheticEe2Unit_PublishesAndRendersItsModelWithNonBackgroundPixels()
    {
        var userRoot = NewSandboxRoot("ee2-synthetic-render-user");
        var proofDirectory = ProofDirectory();
        try
        {
            using var game = CreateEngineGame(userRoot);
            using var provider = Ee2ModelProvider.Open(game, Database(), Graphics(), new MemoryFileSystem());

            var result = provider.Publish(Request());
            Assert.True(
                result.Succeeded,
                $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");
            Assert.DoesNotContain(result.Diagnostics, d => d.IsError);

            // The model installs under the source-qualified runtime name and resolves from the store.
            var runtimeName = $"ee2:{ModelKey}";
            var model = game.AssetStore.Models.GetByName(runtimeName);
            Assert.NotNull(model);

            // Warm-up frame: the first textured pipeline execution after device creation is unstable.
            // The synthetic NIF names hull.tga, which no source supplies, so it renders untextured
            // (a warning diagnostic, not an error: the fallback keeps the material's diffuse colour).
            var warmUpPath = Path.Combine(proofDirectory, "warmup.png");
            StandaloneModelCapture.Capture(
                game,
                model!,
                game.AssetStore.LoadContext,
                warmUpPath,
                new Size(CaptureSize, CaptureSize),
                null,
                Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
                    * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification));
            output.WriteLine($"warm-up (discarded): {warmUpPath}");

            var outputPath = Path.Combine(proofDirectory, "ee2-synthetic-maceman.png");
            StandaloneModelCapture.Capture(
                game,
                model!,
                game.AssetStore.LoadContext,
                outputPath,
                new Size(CaptureSize, CaptureSize),
                null,
                Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians)
                    * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification));
            output.WriteLine($"synthetic ee2 render: {outputPath}");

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
                $"Capture '{outputPath}' shows only background pixels; the model '{runtimeName}' did not render.");
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }
}
