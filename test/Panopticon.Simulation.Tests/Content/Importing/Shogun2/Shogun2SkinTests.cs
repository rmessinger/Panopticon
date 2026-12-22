using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack checks for skinned format 1 VMPF parts: embedded skeletons, weight and bone-index validity,
/// posed deformation, and the census over all entries. Requires SHOGUN2_PATH. Expected values: deep dive
/// section 4 ("Skinning storage", "Skin check") and section 5 ("Import").
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2SkinTests
{
    private const string Extension = ".variant_part_mesh";
    private const string HeadPath = @"variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh";
    private const string HorsePath = @"variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh";
    private const string HorseStem = "variantmodels/unitparts/horse/_horseparts/chestnut/texture";
    private const string YariChargeClip = "animations/shogun_animation/battle/men/yari/yari_charge/yar_charge_599cm.anim";
    private const string HorseIdleClip = "animations/shogun_animation/battle/animals/horse/horse_combat_idle_01.anim";
    private const int ExpectedEntries = 563;
    private const int ManBoneCount = 48;
    private const int HorseBoneCount = 40;
    private const float WeightTolerance = 1e-5f;
    private const float BindTolerance = 0.002f;
    private const float MinPoseMove = 0.01f;

    private static readonly string[] ExpectedFailureReasons =
    {
        "no reference clip mapped for skeleton 'campaign_ship'",
        "version 0 skinned part has no skeleton name",
    };

    private readonly ITestOutputHelper _output;

    public Shogun2SkinTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void HeadAndHorseBodyImportSkinnedWithEmbeddedSkeletons()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);

        var head = new Rmv2ModelImporter().ImportModel(HeadPath, context);
        AssertSkinnedModel(head!, ManBoneCount);

        var horse = new Rmv2ModelImporter().ImportPart(HorsePath, HorseStem, context);
        AssertSkinnedModel(horse!, HorseBoneCount);
    }

    [Shogun2Fact]
    public void PosedClipsMoveSkinnedVerticesAndBindMatchesStaticBlend()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);

        var head = new Rmv2ModelImporter().ImportModel(HeadPath, context);
        var headAnimation = new Shogun2AnimationImporter().ImportAnimation(YariChargeClip, context);
        Assert.NotNull(headAnimation);
        AssertPoseMoves(fileSystem, HeadPath, head!, headAnimation!, 12, out var headMove);
        _output.WriteLine($"Head pose (yari charge frame 12): max displacement {headMove:F4} m.");

        var horse = new Rmv2ModelImporter().ImportPart(HorsePath, HorseStem, context);
        var horseAnimation = new Shogun2AnimationImporter().ImportAnimation(HorseIdleClip, context);
        Assert.NotNull(horseAnimation);
        AssertPoseMoves(fileSystem, HorsePath, horse!, horseAnimation!, 30, out var horseMove);
        _output.WriteLine($"Horse body pose (combat idle frame 30): max displacement {horseMove:F4} m.");
    }

    [Shogun2Fact]
    public void CensusOverAllVmpfEntriesReportsInfluenceAndFailureCounts()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*" + Extension, SearchOption.AllDirectories).ToList();
        Assert.Equal(ExpectedEntries, entries.Count);

        var context = new AssetImportContext(fileSystem, null);
        var skinnedParts = 0;
        var staticParts = 0;
        var oneInfluence = 0L;
        var twoInfluence = 0L;
        var maxInfluences = 0;
        var maxWeightError = 0.0f;
        var failures = new List<(string Path, string Reason)>();
        foreach (var entry in entries)
        {
            var file = ReadPartFile(entry);
            var importer = new Rmv2ModelImporter();
            try
            {
                var model = importer.ImportModel(entry.FilePath, context);
                foreach (var subObject in model!.SubObjects)
                {
                    if (subObject.RenderObject is not ImportedMesh mesh)
                    {
                        continue;
                    }

                    if (!mesh.IsSkinned)
                    {
                        staticParts++;
                        continue;
                    }

                    skinnedParts++;
                    foreach (var vertex in mesh.Vertices)
                    {
                        maxWeightError = MathF.Max(maxWeightError, MathF.Abs(vertex.BoneWeight0 + vertex.BoneWeight1 - 1.0f));
                    }
                }

                if (file.VertexFormat == 1)
                {
                    foreach (var part in file.Parts)
                    {
                        foreach (var vertex in part.Vertices)
                        {
                            var count = vertex.Weight0 < 255 ? 2 : 1;
                            if (count == 2)
                            {
                                twoInfluence++;
                            }
                            else
                            {
                                oneInfluence++;
                            }

                            maxInfluences = Math.Max(maxInfluences, count);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
            {
                failures.Add((entry.FilePath, ex.Message));
            }
        }

        _output.WriteLine($"Census: {entries.Count} entries; skinned meshes {skinnedParts}, static meshes {staticParts}.");
        _output.WriteLine($"Census: skinned vertices with 1 influence {oneInfluence}, with 2 influences {twoInfluence}.");
        _output.WriteLine($"Census: max influences per vertex {maxInfluences}; max |weight sum - 1| {maxWeightError:E2}.");
        _output.WriteLine($"Census: failures {failures.Count}.");
        foreach (var group in failures.GroupBy(f => f.Reason).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            _output.WriteLine($"  {group.Count()} x {group.Key}");
        }

        Assert.Equal(6, failures.Count);
        foreach (var (_, reason) in failures)
        {
            Assert.True(
                ExpectedFailureReasons.Any(expected => reason.Contains(expected, StringComparison.Ordinal)),
                $"Unexpected failure reason: {reason}");
        }

        Assert.Equal(2, maxInfluences);
        Assert.True(maxWeightError <= WeightTolerance, $"max weight error {maxWeightError}");
    }

    private static void AssertSkinnedModel(ImportedModel model, int boneCount)
    {
        Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);
        Assert.Equal(boneCount, model.Skeleton.Bones.Count);
        var mesh = (ImportedMesh)model.SubObjects.Single().RenderObject;
        Assert.True(mesh.IsSkinned);
        foreach (var vertex in mesh.Vertices)
        {
            Assert.InRange(vertex.BoneWeight0 + vertex.BoneWeight1, 1.0f - WeightTolerance, 1.0f + WeightTolerance);
            Assert.True(vertex.BoneIndex0 < (uint)boneCount, $"bone {vertex.BoneIndex0} of {boneCount}");
            Assert.True(vertex.BoneIndex1 < (uint)boneCount, $"bone {vertex.BoneIndex1} of {boneCount}");
        }
    }

    /// <summary>
    /// Binds the bind-frame skin to the static blend of <c>GetBindPose</c>, then poses the model with the clip and
    /// checks that skinned positions are finite and that at least one vertex moves by more than <see cref="MinPoseMove"/>.
    /// </summary>
    private static void AssertPoseMoves(
        FileSystem fileSystem,
        string path,
        ImportedModel model,
        ImportedAnimation animation,
        int frame,
        out float maxMove)
    {
        var mesh = (ImportedMesh)model.SubObjects.Single().RenderObject;
        var file = ReadPartFile(fileSystem.GetFile(path)!);
        var clipPath = ClipPathOf(file.SkeletonName);
        var clip = AnimFile.Read(OpenStream(fileSystem, clipPath), clipPath);
        var oracle = file.Parts[0].GetBindPose(clip.ComputeWorldTransforms(0)).Positions;

        var bindWorlds = SyntheticVmpfBuilder.BindWorlds(model.Skeleton);
        var posedWorlds = SyntheticVmpfBuilder.ComposeRuntimeWorlds(animation, model.Skeleton, frame);
        var firstWorlds = SyntheticVmpfBuilder.ComposeRuntimeWorlds(animation, model.Skeleton, 0);
        maxMove = 0.0f;
        var maxFromFirst = 0.0f;
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var vertex = mesh.Vertices[i];
            var bind = SyntheticVmpfBuilder.SkinVertex(model.Skeleton, bindWorlds, vertex);
            var expected = Shogun2AxisSystem.ToEnginePosition(oracle[i]);
            Assert.True(Vector3.Distance(expected, bind) <= BindTolerance, $"vertex {i} bind {bind} vs {expected}");

            var posed = SyntheticVmpfBuilder.SkinVertex(model.Skeleton, posedWorlds, vertex);
            Assert.True(
                float.IsFinite(posed.X) && float.IsFinite(posed.Y) && float.IsFinite(posed.Z),
                $"vertex {i} posed {posed} is not finite");
            maxMove = MathF.Max(maxMove, Vector3.Distance(bind, posed));
            var first = SyntheticVmpfBuilder.SkinVertex(model.Skeleton, firstWorlds, vertex);
            maxFromFirst = MathF.Max(maxFromFirst, Vector3.Distance(first, posed));
        }

        // Frame 0 of these clips is not the reference bind, so the bind-relative figure includes the clip's
        // root translation. The clip-frame-0-relative figure is the motion of the frame itself.
        Assert.True(maxMove > MinPoseMove, $"{path} frame {frame}: max displacement from bind {maxMove} m");
        Assert.True(maxFromFirst > MinPoseMove, $"{path} frame {frame}: max displacement from clip frame 0 {maxFromFirst} m");
    }

    private static string ClipPathOf(string skeletonName)
    {
        Assert.True(Shogun2ReferencePoses.TryGet(skeletonName, out var clipPath));
        return clipPath;
    }

    private static VmpfFile ReadPartFile(FileSystemEntry entry)
    {
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return VmpfFile.Read(buffered, entry.FilePath);
    }

    private static Stream OpenStream(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidOperationException($"Missing '{path}'.");
        using var stream = entry.Open();
        var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return buffered;
    }
}
