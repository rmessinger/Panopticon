#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.Pack;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Installed THREE KINGDOMS proof clips bound to real weighted models. Read-only; requires THREE_KINGDOMS_PATH.
/// Skinning is composed on the CPU from the runtime bone instances and the imported inverse binds, without a device.
/// </summary>
public sealed class ThreeKingdomsAnimationBindingInstalledTests
{
    private const string MaleIdlePath = "animations/battle/character/male01/infantry/inf_2h250/active_idles/inf_2h250_idle_active_01.anim";
    private const string MaleAttackPath = "animations/battle/character/male01/infantry/inf_2h250/attacks/inf_2h250_atk_stb_high_03.anim";
    private const string MaleChargePath = "animations/battle/character/male01/infantry/inf_2h250/locomotion/inf_2h250_charge_03.anim";
    private const string HorseAttackPath = "animations/battle/mount/horse01/hr01_1h095/attack/hr1_1h095_attack_02.anim";
    private const string MaleBodyPath = "variantmeshes/_variantmodels/character/human/male/chinese/merged_vmd/unit_medium_iron_partial_1/unit_medium_iron_partial_1_2.wsmodel";
    private const string HorseBodyPath = "variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel";

    // Measured skin displacement floor for an attack pose; the measured values are logged.
    private const float MinAttackDisplacement = 0.01f;

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsAnimationBindingInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledProofClipsImportAndBindToMatchingHierarchy()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var models = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());
        var importer = new ThreeKingdomsAnimationImporter();
        ModelBoneHierarchy male = new(models.ImportModel(MaleBodyPath, context)!.Skeleton);
        ModelBoneHierarchy horse = new(models.ImportModel(HorseBodyPath, context)!.Skeleton);

        var proofs = new (string Path, ModelBoneHierarchy Hierarchy)[]
        {
            (MaleIdlePath, male),
            (MaleAttackPath, male),
            (MaleChargePath, male),
            (HorseAttackPath, horse),
        };
        foreach ((string path, ModelBoneHierarchy hierarchy) in proofs)
        {
            ImportedAnimation imported = importer.ImportAnimation(path, context)!;
            Assert.NotNull(imported);
            ThreeKingdomsAnimFile file = ReadClip(fileSystem, path);

            BoundModelAnimation bound = ImportedAnimationMaterializer.Materialize(imported).Bind(hierarchy);
            Assert.Equal(imported.Channels.Count, bound.Clips.Length);

            var names = imported.Channels.Select(channel => channel.Target.BoneName).ToArray();
            int missing = names.Count(name => !hierarchy.Bones.Any(bone => bone.Name == name));
            int ambiguous = names.Count(name => hierarchy.Bones.Count(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)) > 1);
            Assert.Equal(0, missing);
            Assert.Equal(0, ambiguous);

            _output.WriteLine(
                $"{path}: skeleton={file.SkeletonName} duration={imported.Duration.TotalSeconds:F4}s fps={file.FramesPerSecond} " +
                $"frames={file.FrameCount} bones={file.BoneCount} channels={imported.Channels.Count} " +
                $"targets={names.Distinct(StringComparer.Ordinal).Count()} bound={bound.Clips.Length} missing={missing} ambiguous={ambiguous}");
        }
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledWeightedSkinsStayFiniteAndAttackMovesVertices()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var models = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());
        var importer = new ThreeKingdomsAnimationImporter();

        ImportedModel male = models.ImportModel(MaleBodyPath, context)!;
        ImportedAnimation maleAttack = importer.ImportAnimation(MaleAttackPath, context)!;
        Measurement maleMeasurement = MeasureSkin(male, maleAttack, TimeSpan.FromSeconds(1.0));
        LogMeasurement("male body attack t=1.0s", maleMeasurement);

        ImportedModel horse = models.ImportModel(HorseBodyPath, context)!;
        ImportedAnimation horseAttack = importer.ImportAnimation(HorseAttackPath, context)!;
        TimeSpan horseTime = TimeSpan.FromSeconds(horseAttack.Duration.TotalSeconds / 2);
        Measurement horseMeasurement = MeasureSkin(horse, horseAttack, horseTime);
        LogMeasurement($"horse attack t={horseTime.TotalSeconds:F4}s", horseMeasurement);

        foreach (Measurement measurement in new[] { maleMeasurement, horseMeasurement })
        {
            Assert.True(measurement.AllFinite);
            Assert.True(measurement.MaxBindDeviation < 1e-3f, $"bind pose deviates by {measurement.MaxBindDeviation}");
            Assert.True(measurement.MaxDisplacement > MinAttackDisplacement, $"attack displacement {measurement.MaxDisplacement} m");
        }
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledMaleAttackOracleUpperarmRightWorldOriginAtOneSecond()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var models = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());
        var importer = new ThreeKingdomsAnimationImporter();

        ImportedModel male = models.ImportModel(MaleBodyPath, context)!;
        var hierarchy = new ModelBoneHierarchy(male.Skeleton);
        Assert.Equal("upperarm_right", hierarchy.Bones[22].Name);

        ImportedAnimation attack = importer.ImportAnimation(MaleAttackPath, context)!;
        Matrix4x4[] worlds = Worlds(Sample(attack, hierarchy, TimeSpan.FromSeconds(1.0)), hierarchy);

        var origin = new Vector3(worlds[22].M41, worlds[22].M42, worlds[22].M43);
        var expected = new Vector3(0.53255f, -0.04852f, 1.24359f);
        float error = Vector3.Distance(origin, expected);
        _output.WriteLine($"upperarm_right world origin={origin} expected={expected} error={error:G4} m");
        Assert.True(error <= 0.001f, $"upperarm_right origin {origin} differs from {expected} by {error} m");
    }

    private sealed record Measurement(float MaxBindDeviation, float MaxDisplacement, bool AllFinite, int Vertices, int Bones);

    private void LogMeasurement(string label, Measurement measurement)
    {
        _output.WriteLine(
            $"{label}: vertices={measurement.Vertices} bones={measurement.Bones} " +
            $"maxBindDeviation={measurement.MaxBindDeviation:G4} m maxDisplacement={measurement.MaxDisplacement:G4} m " +
            $"allFinite={measurement.AllFinite}");
    }

    /// <summary>Skins the mesh at the bind pose and at the sampled animation time, measuring displacement from bind.</summary>
    private static Measurement MeasureSkin(ImportedModel model, ImportedAnimation animation, TimeSpan time)
    {
        var hierarchy = new ModelBoneHierarchy(model.Skeleton);
        var rest = hierarchy.Bones.Select(bone => new ModelBoneInstance(bone)).ToArray();
        Matrix4x4[] bindSkins = Skins(hierarchy, Worlds(rest, hierarchy));
        Matrix4x4[] posedSkins = Skins(hierarchy, Worlds(Sample(animation, hierarchy, time), hierarchy));

        float maxBindDeviation = 0f;
        float maxDisplacement = 0f;
        bool allFinite = true;
        int vertexCount = 0;
        foreach (ImportedSubObject subObject in model.SubObjects)
        {
            var mesh = Assert.IsType<ImportedMesh>(subObject.RenderObject);
            Assert.True(mesh.IsSkinned, $"sub-object '{subObject.FullName}' is not skinned");
            vertexCount += mesh.Vertices.Count;
            foreach (ImportedVertex vertex in mesh.Vertices)
            {
                Vector3 bindPosition = Skin(vertex, bindSkins);
                Vector3 posed = Skin(vertex, posedSkins);
                allFinite &= IsFinite(posed);
                maxBindDeviation = MathF.Max(maxBindDeviation, Vector3.Distance(bindPosition, vertex.Position));
                maxDisplacement = MathF.Max(maxDisplacement, Vector3.Distance(posed, bindPosition));
            }
        }

        return new Measurement(maxBindDeviation, maxDisplacement, allFinite, vertexCount, hierarchy.Bones.Length);
    }

    /// <summary>Row-vector skinning matrix per bone: inverse bind followed by the world transform, as ModelInstance uploads.</summary>
    private static Matrix4x4[] Skins(ModelBoneHierarchy hierarchy, Matrix4x4[] worlds)
    {
        return hierarchy.Bones.Select((bone, index) => bone.InverseBindMatrix * worlds[index]).ToArray();
    }

    private static Vector3 Skin(ImportedVertex vertex, Matrix4x4[] skins)
    {
        var result = Vector3.Zero;
        result += Weighted(vertex.Position, vertex.BoneIndex0, vertex.BoneWeight0, skins);
        result += Weighted(vertex.Position, vertex.BoneIndex1, vertex.BoneWeight1, skins);
        result += Weighted(vertex.Position, vertex.BoneIndex2, vertex.BoneWeight2, skins);
        result += Weighted(vertex.Position, vertex.BoneIndex3, vertex.BoneWeight3, skins);
        return result;
    }

    private static Vector3 Weighted(Vector3 position, uint boneIndex, float weight, Matrix4x4[] skins)
    {
        if (weight == 0f)
        {
            return Vector3.Zero;
        }

        Assert.True(boneIndex < skins.Length, $"bone index {boneIndex} outside {skins.Length} bones");
        return weight * Vector3.Transform(position, skins[boneIndex]);
    }

    /// <summary>Plays the animation at a fixed time through the runtime: materialize, bind, one update to <paramref name="time"/>.</summary>
    private static ModelBoneInstance[] Sample(ImportedAnimation imported, ModelBoneHierarchy hierarchy, TimeSpan time)
    {
        BoundModelAnimation bound = ImportedAnimationMaterializer.Materialize(imported).Bind(hierarchy);
        ModelBoneInstance[] instances = hierarchy.Bones.Select(bone => new ModelBoneInstance(bone)).ToArray();
        var playback = new AnimationInstance(instances, bound, AnimationMode.Once, AnimationFlags.None, null, null);
        playback.Play();
        playback.Update(new TimeInterval(time, time));
        return instances;
    }

    /// <summary>Row-vector world transforms with parents first, as ModelInstance composes them.</summary>
    private static Matrix4x4[] Worlds(ModelBoneInstance[] instances, ModelBoneHierarchy hierarchy)
    {
        var worlds = new Matrix4x4[instances.Length];
        for (int index = 0; index < instances.Length; index++)
        {
            ModelBone? parent = hierarchy.Bones[index].Parent;
            worlds[index] = instances[index].Matrix * (parent is null ? Matrix4x4.Identity : worlds[parent.Index]);
        }

        return worlds;
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static ThreeKingdomsAnimFile ReadClip(PackFileSystem fileSystem, string path)
    {
        FileSystemEntry entry = Assert.IsType<FileSystemEntry>(fileSystem.GetFile(path));
        using Stream stream = entry.Open();
        return ThreeKingdomsAnimFile.Read(stream, path);
    }
}
