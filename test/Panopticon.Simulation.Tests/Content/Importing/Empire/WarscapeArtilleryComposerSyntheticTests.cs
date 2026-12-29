using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Install-free tests of <see cref="WarscapeArtilleryComposer"/> on synthetic packs for both titles: the unit's gun chain,
/// the composed piece on the STAND bind, slot clips bound to STAND, the destroyed piece, and reasons for missing rows.
/// </summary>
public sealed class WarscapeArtilleryComposerSyntheticTests
{
    private const string Unit = "test_cannon_unit";
    private const string NoGunUnit = "test_cannon_no_gun";
    private const string Gun = "test_gun";
    private const string MissingGun = "absent_gun";
    private const string Model = "test_cannon";
    private const string Destruction = "test_cannon_destruction";
    private const string Textures = "EngineModels/Textures";
    private const string LodPath = "engine/cannon/test_cannon_lod1.animatable_rigid_model";
    private const string DestructionPath = "engine/cannon/test_cannon_destruction.rigid_model_animation";
    private const string StandPath = "animations/engine/cannon/stand.anim";
    private const string FirePath = "animations/engine/cannon/fire.anim";

    [Theory]
    [InlineData("Empire")]
    [InlineData("Napoleon")]
    public void ResolvesTheGunChainFromTheUnitRow(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            BindingOutcome<WarscapeArtilleryBinding> outcome = new WarscapeArtilleryComposer(fileSystem, title, null).Resolve(Unit);

            Assert.True(outcome.IsBound, outcome.Reason);
            WarscapeArtilleryBinding binding = outcome.Value!;
            Assert.Equal(Gun, binding.GunType);
            Assert.Equal(Model, binding.Model);
            Assert.Equal(Textures, binding.TextureDirectory);
            Assert.Equal(LodPath, Assert.Single(binding.Lods).Path);
            Assert.Equal("engine_cannon", binding.GunAnimationsTable);
            Assert.Equal(StandPath, binding.Slots["STAND"].Variants[0].File.Path);
            Assert.Equal(FirePath, binding.Slots["FIRE"].Variants[0].File.Path);
            Assert.Equal(new[] { "RETURN_TO_FIRING_POSITION", "STEP_FORWARD" }, binding.UnboundSlots.Keys.OrderBy(key => key, StringComparer.Ordinal));
            Assert.Equal(Destruction, binding.DestructionKey);
            Assert.Equal(DestructionPath, binding.DestructionAnimation.Path);
        }, Content(titleName));
    }

    [Theory]
    [InlineData("Empire")]
    [InlineData("Napoleon")]
    public void ComposeUsesTheStandFrameZeroSkeletonAndTheModelTextureDirectory(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            BindingOutcome<ImportedModel> outcome = new WarscapeArtilleryComposer(fileSystem, title, null).Compose(Unit);

            Assert.True(outcome.IsBound, outcome.Reason);
            ImportedModel model = outcome.Value!;
            Assert.Equal(new[] { "root", "arm" }, model.Skeleton.Bones.Select(bone => bone.Name));
            Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
            ImportedSubObject part = Assert.Single(model.SubObjects);
            Assert.Equal(1, part.ParentBoneIndex);
            Assert.Equal("EngineModels/Textures/cannon_diffuse.dds", BaseColour(part));
        }, Content(titleName));
    }

    [Theory]
    [InlineData("Empire")]
    [InlineData("Napoleon")]
    public void SlotClipIsBoundToTheStandFrameZero(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            BindingOutcome<ImportedAnimation> outcome = new WarscapeArtilleryComposer(fileSystem, title, null).ImportSlot(Unit, "FIRE");

            Assert.True(outcome.IsBound, outcome.Reason);
            ImportedAnimation animation = outcome.Value!;
            Assert.Equal(2 * 4, animation.Channels.Count);
            // Fire frame 0 has root z = 2 and STAND has z = 3 (source space). The offset at frame 0 is that difference
            // in engine space, not the identity that a clip bound to its own frame 0 would give.
            Vector3 expected = Shogun2AxisSystem.ToEngineDirection(new Vector3(0, 0, -1));
            Vector3 actual = new(
                RootKeyframe(animation, ImportedAnimationChannelType.TranslationX).FloatValue,
                RootKeyframe(animation, ImportedAnimationChannelType.TranslationY).FloatValue,
                RootKeyframe(animation, ImportedAnimationChannelType.TranslationZ).FloatValue);
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"root offset {actual}, expected {expected}.");
        }, Content(titleName));
    }

    [Theory]
    [InlineData("Empire")]
    [InlineData("Napoleon")]
    public void ComposeDestructionImportsTheModelAndItsClip(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            BindingOutcome<WarscapeDestructionPiece> outcome = new WarscapeArtilleryComposer(fileSystem, title, null).ComposeDestruction(Unit);

            Assert.True(outcome.IsBound, outcome.Reason);
            Assert.Equal(new[] { 1 }, outcome.Value!.Model.SubObjects.Select(subObject => subObject.ParentBoneIndex));
            Assert.Equal(2 * 4, outcome.Value.Animation.Channels.Count);
        }, Content(titleName));
    }

    [Theory]
    [InlineData("Empire")]
    [InlineData("Napoleon")]
    public void MissingGunTypesRowGivesAReason(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            BindingOutcome<WarscapeArtilleryBinding> outcome = new WarscapeArtilleryComposer(fileSystem, title, null).Resolve(NoGunUnit);

            Assert.False(outcome.IsBound);
            Assert.Equal($"gun type '{MissingGun}' has no gun_types row", outcome.Reason);
        }, Content(titleName));
    }

    private static WarscapeSyntheticContent Content(string titleName)
    {
        var title = Enum.Parse<WarscapeTitle>(titleName);
        var content = WarscapeSyntheticContent.Standard(title);
        var schemas = content.Schemas;
        var gunTypes = WarscapeSchemas.GunTypesFor(title);

        content.AddRow(schemas.Units, ("key", Unit), ("class", "artillery"));
        content.AddRow(schemas.Units, ("key", NoGunUnit), ("class", "artillery"));
        content.AddRow(schemas.UnitStatsLand, ("key", Unit), ("gun_type", Gun));
        content.AddRow(schemas.UnitStatsLand, ("key", NoGunUnit), ("gun_type", MissingGun));
        content.AddRow(gunTypes,
            ("gun_type", Gun),
            ("battle_entity", "battle_cannon"),
            ("model", Model),
            ("gun_animations_table", "engine_cannon"),
            ("destruction_animation", Destruction),
            ("engine_type", "test_engine"));

        content.AddRow(schemas.WarscapeAnimated, ("key", Model), ("texture_filename_base", Textures), ("category", "artillery"));
        content.AddRow(schemas.WarscapeAnimated, ("key", Destruction), ("texture_filename_base", Textures), ("category", "artillery"));
        content.AddRow(schemas.WarscapeAnimatedLod, ("key", Model), ("filename", LodPath), ("range", 0f), ("animated", Model));
        content.AddRow(schemas.WarscapeAnimatedLod, ("key", Destruction), ("filename", DestructionPath), ("range", 0f), ("animated", Destruction));

        content.AddText("animations/animation_tables/animation_tables.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            "animation_table man_musket",
            "{",
            "\tskeleton_type\tman",
            "\tfragment\tman_common_fragment",
            "\tfragment\tmusket_fragment",
            "}",
            "animation_table engine_cannon",
            "{",
            "\tskeleton_type\tengine",
            "\tfragment\tland_cannon_fragment",
            "}"));
        content.AddText("animations/battleconfiguration/land_cannon_fragment.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            $"STAND filename = \"{StandPath}\"",
            $"FIRE filename = \"{FirePath}\""));

        content.AddBytes(StandPath, Stand());
        content.AddBytes(FirePath, Fire());
        content.AddBytes(LodPath, WarscapeEngineModelBuilder.BuildAnimatable([(Part(), 1u)]));
        content.AddBytes(DestructionPath, WarscapeEngineModelBuilder.BuildAnimation([(Part(), 1u)], Stand()));
        content.AddBytes(Textures + "/cannon_diffuse.dds", WarscapeEngineModelBuilder.Dxt1Texture());
        return content;
    }

    private static WarscapeRigidMeshSpec Part()
    {
        return new WarscapeRigidMeshSpec
        {
            Diffuse = "cannon_diffuse",
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(0.5f, 0.25f, 0.0f), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(0.0f, 0.5f, 0.25f), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(0.25f, 0.0f, 0.5f), Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
    }

    private static byte[] Stand()
    {
        return WarscapeEngineModelBuilder.BuildClip(
            [("root", -1), ("arm", 0)],
            [
                [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
                [(new Vector3(1, 2, 3), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            ]);
    }

    private static byte[] Fire()
    {
        return WarscapeEngineModelBuilder.BuildClip(
            [("root", -1), ("arm", 0)],
            [
                [(new Vector3(1, 2, 2), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
                [(new Vector3(1, 2, 2.5f), Quaternion.Identity), (new Vector3(0, 1, 0), Quaternion.Identity)],
            ]);
    }

    private static ImportedKeyframe RootKeyframe(ImportedAnimation animation, ImportedAnimationChannelType type)
    {
        return animation.Channels.Single(channel => channel.Target.BoneName == "root" && channel.ChannelType == type).Keyframes[0];
    }

    private static string BaseColour(ImportedSubObject subObject)
    {
        var mesh = Assert.IsType<ImportedMesh>(subObject.RenderObject);
        return mesh.Materials[0].PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath;
    }
}
