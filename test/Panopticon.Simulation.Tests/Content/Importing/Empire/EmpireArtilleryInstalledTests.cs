using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Installed proof artillery piece (12_lber_land_cannon). Interactive: requires EMPIRE_TOTAL_WAR_PATH. Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireArtilleryInstalledTests
{
    private const string Unit = "12_lber_land_cannon";
    private const float LengthMetres = 3.56f;

    private readonly ITestOutputHelper _output;

    public EmpireArtilleryInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void ProofPieceResolvesItsChainAndComposesOnTheStandBind()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new WarscapeArtilleryComposer(fileSystem, WarscapeTitle.Empire, new ExternalImportDiagnostics());

        var resolved = composer.Resolve(Unit);
        Assert.True(resolved.IsBound, resolved.Reason);
        WarscapeArtilleryBinding binding = resolved.Value!;
        Assert.Equal("cannon_12_pounder", binding.GunType);
        Assert.Equal("Field_Cannon_12lb", binding.Model);
        Assert.Equal("EngineModels/Textures", binding.TextureDirectory);
        Assert.Equal("engine_cannon", binding.GunAnimationsTable);
        var clips = binding.Slots.Values.SelectMany(slot => slot.Variants.Select(variant => variant.File.Path)).ToList();
        foreach (string name in new[] { "idle", "fire1", "finishfire", "move_forward" })
        {
            Assert.Contains(clips, path => path.EndsWith($"cannon_anim_{name}.anim", StringComparison.OrdinalIgnoreCase));
        }

        var composed = composer.Compose(Unit);
        Assert.True(composed.IsBound, composed.Reason);
        ImportedModel model = composed.Value!;
        Assert.Equal(4, model.SubObjects.Count);

        var bounds = WarscapeArtilleryPose.Bounds(model.SubObjects, model.Skeleton);
        _output.WriteLine($"intact bounds min {bounds.Min} max {bounds.Max} length {bounds.Max.X - bounds.Min.X}");
        foreach (var part in model.SubObjects)
        {
            var extent = WarscapeArtilleryPose.Bounds([part], model.Skeleton);
            _output.WriteLine($"  part {part.FullName} bone {part.ParentBoneIndex} extent {extent.Min} to {extent.Max}");
        }

        Assert.InRange(bounds.Min.Z, -0.01f, 0.01f);
        Assert.InRange(bounds.Max.X - bounds.Min.X, LengthMetres - 0.02f, LengthMetres + 0.02f);
        Assert.InRange(bounds.Max.Z - bounds.Min.Z, 1.48f, 1.52f);

        foreach (string boneName in new[] { "bone_leftwheel", "bone_rightwheel" })
        {
            int bone = model.Skeleton.Bones.ToList().FindIndex(b => b.Name == boneName);
            Assert.True(bone >= 0, $"no bone '{boneName}' in the STAND skeleton");
            var wheel = model.SubObjects.Where(part => part.ParentBoneIndex == bone).ToList();
            Assert.Single(wheel);
            var box = WarscapeArtilleryPose.Bounds(wheel, model.Skeleton);
            var extent = new[] { box.Max.X - box.Min.X, box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z };
            Array.Sort(extent);
            _output.WriteLine($"wheel {boneName} extents {extent[0]} {extent[1]} {extent[2]} lowest z {box.Min.Z}");
            Assert.InRange(extent[1], 1.49f, 1.51f);
            Assert.InRange(extent[2], 1.49f, 1.51f);
            Assert.InRange(box.Min.Z, -0.01f, 0.01f);
        }
    }

    [EmpireFact]
    public void FireClipMovesTheRootBackAboutOneAndAHalfMetres()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new WarscapeArtilleryComposer(fileSystem, WarscapeTitle.Empire, new ExternalImportDiagnostics());
        var fire = composer.ImportSlot(Unit, "FIRE");
        Assert.True(fire.IsBound, fire.Reason);

        var composed = composer.Compose(Unit).Value!;
        string root = composed.Skeleton.Bones[0].Name;
        int last = fire.Value!.Channels.First(channel => channel.Target.BoneName == root).Keyframes.Count - 1;
        Vector3 start = WarscapeArtilleryPose.Translation(fire.Value, root, 0);
        Vector3 end = WarscapeArtilleryPose.Translation(fire.Value, root, last);
        _output.WriteLine($"root {root} moves {end - start} over {last} keyframes");
        Assert.InRange(Math.Abs((end - start).X), 1.53f - 0.05f, 1.53f + 0.05f);
    }

    [EmpireFact]
    public void ReturnClipBindsToTheStandFrameZero()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new WarscapeArtilleryComposer(fileSystem, WarscapeTitle.Empire, new ExternalImportDiagnostics());
        var ret = composer.ImportSlot(Unit, "RETURN_TO_FIRING_POSITION");
        Assert.True(ret.IsBound, ret.Reason);

        string root = composer.Compose(Unit).Value!.Skeleton.Bones[0].Name;
        int last = ret.Value!.Channels.First(channel => channel.Target.BoneName == root).Keyframes.Count - 1;
        Vector3 first = WarscapeArtilleryPose.Translation(ret.Value, root, 0);
        Vector3 end = WarscapeArtilleryPose.Translation(ret.Value, root, last);
        _output.WriteLine($"root {root} RETURN first {first} last {end}");
        Assert.InRange(first.X, -1.53f - 0.02f, -1.53f + 0.02f);
        Assert.InRange(end.X, -0.02f, 0.02f);
    }

    [EmpireFact]
    public void DestroyedPieceFrameZeroMatchesTheIntactBounds()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var composer = new WarscapeArtilleryComposer(fileSystem, WarscapeTitle.Empire, new ExternalImportDiagnostics());
        var intact = composer.Compose(Unit).Value!;
        var destroyed = composer.ComposeDestruction(Unit);
        Assert.True(destroyed.IsBound, destroyed.Reason);

        var intactBounds = WarscapeArtilleryPose.Bounds(intact.SubObjects, intact.Skeleton);
        var destroyedBounds = WarscapeArtilleryPose.Bounds(destroyed.Value!.Model.SubObjects, destroyed.Value.Model.Skeleton);
        _output.WriteLine($"intact {intactBounds.Min} to {intactBounds.Max}; destroyed {destroyedBounds.Min} to {destroyedBounds.Max}");
        Assert.InRange(destroyedBounds.Min.X - intactBounds.Min.X, -0.02f, 0.02f);
        Assert.InRange(destroyedBounds.Max.X - intactBounds.Max.X, -0.02f, 0.02f);
        Assert.InRange(destroyedBounds.Max.Y - intactBounds.Max.Y, -0.02f, 0.02f);
        Assert.InRange(destroyedBounds.Max.Z - intactBounds.Max.Z, -0.02f, 0.02f);
    }
}
