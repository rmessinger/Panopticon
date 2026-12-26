using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Ee2;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Data;
using Panopticon.Tests.Data.Nif;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;
using Rectangle = Panopticon.Mathematics.Rectangle;

namespace Panopticon.Tests.Content.Importing.Units;

/// <summary>
/// OP #1297 review: a unit definition materialized by the shared import path must spawn at unit
/// scale through the normal object path. Every INI object clones <c>DefaultThingTemplate</c>,
/// whose Scale is 1.0, so an imported definition without an authored Scale must behave the same.
/// The scene render pixel-checks the spawned object against an identical frame without it.
/// Requires CNC_GENERALS_PATH for the scene; the EE2 unit is synthetic.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("SerialGameTests")]
public sealed class ImportedUnitSpawnScaleTests(ITestOutputHelper output)
{
    private const string UnitName = "HeavyInfantry1UpgradeEpoch1";

    private const string HumanDdf =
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

    private const string MacemanDdf =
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

    private const string UnitTable =
        """"
        // UPGRADE,UNIT,TYPE,EPOCH,HP,LOS,DAMAGE,RANGE,RELOAD,BUILDTIME,FOOD,WOOD,STONE,GOLD,TIN,DISPLAYNAME,VISUAL,CIV
        HeavyInfantry1UpgradeEpoch1,HeavyInfantry1,"""Unit""",1,75,5,5,0.8,1.5,37,35,0,0,15,10,Maceman,HeavyInfantry1_01,All
        """";

    private const string CombatCsv =
        """"
        // ROWS ARE DEFENDERS,,COLUMNS ARE ATTACKERS,,,,,,
        //,Null,Heavy_Infantry
        Null,0,0
        Light_Infantry,0,100
        Helicopter,0,100
        """";

    private static readonly string[] Exclusions = ["rps", "Garrisonable", "Attack.applyDamageTime", "Cost"];

    private const string ModelKey = "lhi1_maceman_we";

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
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

    private static MemoryFileSystem Database()
    {
        var db = new MemoryFileSystem();
        db.AddFile("db/Units/human.ddf", HumanDdf);
        db.AddFile("db/Units/heavy_infantry1.ddf", MacemanDdf);
        db.AddFile(Ee2SourceFiles.CombatTablePath, CombatCsv);
        db.AddFile(Ee2SourceFiles.DefaultUnitTablePath, UnitTable);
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

    private static Ee2PublishRequest Request() => new(
        UnitTypes: ["HeavyInfantry1"],
        RowKeys: [],
        DdfPaths: ["db/Units/human.ddf", "db/Units/heavy_infantry1.ddf"],
        Epoch: 1,
        Region: "we",
        ExcludedMechanics: Exclusions,
        RpsDamageTypes: new Dictionary<string, string>(),
        DamageEffects: new Dictionary<string, string>(),
        ImpactEffectDamageTypes: new Dictionary<string, string>(),
        GameUnitsPerSourceDistance: 12,
        GameUnitsPerSourceModelUnit: null);

    private static int DifferingPixels(string leftPath, string rightPath)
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
                if (Math.Abs(a.R - b.R) > 2
                    || Math.Abs(a.G - b.G) > 2
                    || Math.Abs(a.B - b.B) > 2)
                {
                    differing++;
                }
            }
        }

        return differing;
    }

    [Fact]
    public void PublishedUnitSpawnsAtUnitScaleThroughTheNormalObjectPath()
    {
        var userRoot = NewSandboxRoot("imported-unit-spawn-scale");
        var proofDirectory = Path.Combine(
            Environment.GetEnvironmentVariable("PANOPTICON_PROOF_DIR") ?? Path.Combine(Path.GetTempPath(), "opencode", "proofs"),
            "imported-unit-spawn-scale");
        Directory.CreateDirectory(proofDirectory);
        try
        {
            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                null);
            using var provider = Ee2ModelProvider.Open(game, Database(), Graphics(), new MemoryFileSystem());
            var result = provider.Publish(Request());
            Assert.True(
                result.Succeeded,
                $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");

            game.StartSinglePlayerGame("maps/alpine assault/alpine assault.map");

            // Pause logic: game.Update then runs LocalLogicTick only, so the tactical view aims
            // the camera on render time and no logic frame advances between the comparison frames.
            game.IsLogicRunning = false;

            var definition = game.AssetStore.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(UnitName);
            Assert.NotNull(definition);
            var generalsDefinition = game.AssetStore.ObjectDefinitions.GetByName("AmericaInfantryRanger");
            Assert.NotNull(generalsDefinition);
            output.WriteLine($"ee2 published Definition.Scale = {definition!.Scale:0.####}");
            output.WriteLine($"generals boot-imported AmericaInfantryRanger Definition.Scale = {generalsDefinition!.Scale:0.####}");

            // Every INI object clones DefaultThingTemplate (Scale = 1.0); the boot import reuses
            // the INI-parsed natives, so the Generals unit carries that scale.
            Assert.Equal(1f, generalsDefinition.Scale, 3);

            // The normal object path: create through the scene collection and never call
            // UpdateTransform (whose scale parameter defaults to 1 and masks the definition).
            var player = game.PlayerManager.GetCivilianPlayer();
            var spawnPosition = new Vector3(470f, 700f, 0f);
            spawnPosition.Z = game.Scene3D.Terrain.GetGroundHeight(new System.Numerics.Vector2(spawnPosition.X, spawnPosition.Y)) ?? 0f;

            var view = game.Scene3D.TacticalView;
            view.SnapHeightAboveGround(15f);
            view.LookAt(spawnPosition);
            game.Panel.EnsureFrame(new Rectangle(0, 0, 320, 320));
            game.Update(Array.Empty<InputMessage>());

            var withoutPath = Path.Combine(proofDirectory, "scene-without-unit.png");
            game.Render();
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, withoutPath);

            var gameObject = game.Scene3D.GameObjects.CreateObject(definition, player);
            Assert.NotNull(gameObject);
            output.WriteLine($"Transform.Scale straight after Scene3D.GameObjects.CreateObject = {gameObject!.Transform.Scale:0.####}");

            // The move-order path: SetTranslation leaves the spawn scale untouched, and the
            // collider refresh is the same immediate one a scenario spawn performs.
            gameObject.SetTranslation(spawnPosition);
            gameObject.UpdateColliders();
            output.WriteLine($"Transform.Scale after SetTranslation = {gameObject.Transform.Scale:0.####}");

            var spawnScale = gameObject.Transform.Scale;
            var spawnScalePath = Path.Combine(proofDirectory, "scene-spawned-unit.png");
            game.Render();
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, spawnScalePath);

            gameObject.SetScale(1f);
            gameObject.UpdateColliders();
            output.WriteLine($"Transform.Scale after SetScale(1) = {gameObject.Transform.Scale:0.####}");
            var unitScalePath = Path.Combine(proofDirectory, "scene-unit-scale.png");
            game.Render();
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, unitScalePath);

            var withoutVsSpawn = DifferingPixels(withoutPath, spawnScalePath);
            var withoutVsUnitScale = DifferingPixels(withoutPath, unitScalePath);
            output.WriteLine($"pixels differing, scene without vs spawned (scale {spawnScale:0.####}): {withoutVsSpawn}");
            output.WriteLine($"pixels differing, scene without vs SetScale(1): {withoutVsUnitScale}");
            output.WriteLine($"PNGs: {withoutPath}, {spawnScalePath}, {unitScalePath}");

            // The spawned unit renders exactly when its transform scale is nonzero: a definition
            // without an authored Scale must spawn at unit scale, like every INI object.
            Assert.Equal(1f, definition.Scale, 3);
            Assert.Equal(1f, gameObject.Transform.Scale, 3);
            if (spawnScale == 0f)
            {
                Assert.Equal(0, withoutVsSpawn);
                Assert.True(withoutVsUnitScale > 8, "A unit-scale object produced no visible pixels.");
            }
            else
            {
                Assert.True(withoutVsSpawn > 8, "A spawned unit produced no visible pixels.");
            }
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }
}
