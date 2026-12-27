using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Ee2;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Content;
using Panopticon.Tests.Data.Nif;
using Xunit;

namespace Panopticon.Tests.Content.Providers;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class Ee2ModelProviderTests
{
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

    private static readonly ContentId Root = new(ContentSource.Ee2, ContentKind.Unit, "HeavyInfantry1UpgradeEpoch1");

    private const string ModelKey = "lhi1_maceman_we";
    private const string WalkKf = "Graphics/Humans/sh_maceman_walk01.kf";

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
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

    internal static MemoryFileSystem Database()
    {
        var db = new MemoryFileSystem();
        db.AddFile("db/Units/human.ddf", HumanDdf);
        db.AddFile("db/Units/heavy_infantry1.ddf", MacemanDdf);
        db.AddFile(Ee2SourceFiles.CombatTablePath, CombatCsv);
        db.AddFile(Ee2SourceFiles.DefaultUnitTablePath, UnitTable);
        return db;
    }

    internal static MemoryFileSystem Graphics()
    {
        var graphics = new MemoryFileSystem();
        graphics.AddFile($"cache/nifcache/{ModelKey}.nifcache", StaticModelBytes());
        foreach (var clip in new[] { "idle01", "walk01", "attack01", "death01" })
        {
            graphics.AddFile($"Graphics/Humans/sh_maceman_{clip}.kf", ClipBytes());
        }

        return graphics;
    }

    internal static Ee2PublishRequest Request() => new(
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

    [GraphicsFact]
    public void Synthetic_ee2_source_publishes_into_its_source_collections_with_a_model()
    {
        var userRoot = NewSandboxRoot("ee2-provider-publish");
        try
        {
            using var game = CreateEngineGame(userRoot);
            using var provider = Ee2ModelProvider.Open(game, Database(), Graphics(), new MemoryFileSystem());

            var result = provider.Publish(Request());

            Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
            Assert.DoesNotContain(result.Diagnostics, d => d.IsError);

            var store = game.AssetStore;
            var definition = store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName("HeavyInfantry1UpgradeEpoch1");
            Assert.NotNull(definition);
            Assert.Null(store.ObjectDefinitions.GetByName("HeavyInfantry1UpgradeEpoch1"));

            // Provenance: every published id belongs to the ee2 source, and the unit is among them.
            var ids = result.Published!.Ids;
            Assert.Contains(Root, ids);
            Assert.All(ids, id => Assert.Equal("ee2", id.Source.Id));

            // Scale: the 0.8 source-distance attack range converts at 12 * 0.3048 m per source distance.
            var attackRange = definition!.WeaponSets.Values.Single().Slots[0].Weapon.Value.AttackRange;
            Assert.Equal(2.92608f, attackRange, 3);

            // The model and its clip install under the source-qualified runtime names.
            Assert.NotNull(store.Models.GetByName($"ee2:{ModelKey}"));
            Assert.NotNull(store.ModelAnimations.GetByName($"ee2:{ModelKey}#kf={WalkKf}"));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }
}
