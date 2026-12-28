using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Census and pose checks for the installed EMPIRE <c>.anim</c> clips. Interactive: requires EMPIRE_TOTAL_WAR_PATH.
/// Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireAnimationInstalledTests
{
    private const string TPosePath = "animations/reference/tpose.anim";
    private const string Lod1Path = "unitmodels/euro_line_infantry_lod1.variant_weighted_mesh";
    private const string IdlePath = "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim";
    private const string WalkPath = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";
    private const float PoseTolerance = 0.003f;

    private readonly ITestOutputHelper _output;

    public EmpireAnimationInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void EveryInstalledAnimIsImportedOrClassified()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var census = WarscapeAnimationCensus.Run("empire", fileSystem);
        census.Report(_output.WriteLine);

        Assert.Equal(3788, census.Total);
        Assert.Equal(3733, census.Imported);
        Assert.Equal(3620, census.FullBind);
        Assert.Equal(53, census.PartialPaths.Count);
        Assert.Equal(60, census.OwnFrameZeroPaths.Count);
        Assert.Equal(22, census.UnsupportedCount("no_bones"));
        Assert.Equal(27, census.UnsupportedCount("records_28_byte"));
        Assert.Equal(4, census.UnsupportedCount("no_bone_names"));
        Assert.Equal(
            new[]
            {
                "animations/men/campaign/cam_thugee/cam_t_matched_stab.anim (non_finite)",
                "animations/men/musket/mus_stand_trained/mus_t_idle_6_alt1.anim (invalid_quaternion)",
            },
            census.Failures);
        Assert.Empty(census.FrameZeroViolations);
    }

    [EmpireFact]
    public void ReferencePoseImportsAsIdentityOffsets()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var animation = Import(fileSystem, TPosePath, diagnostics);

        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton");
        var bones = animation.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
        Assert.Equal(41, bones.Count);
        foreach (var channel in animation.Channels)
        {
            foreach (var keyframe in channel.Keyframes)
            {
                if (channel.ChannelType == ImportedAnimationChannelType.Quaternion)
                {
                    Assert.True(
                        MathF.Abs(keyframe.QuaternionValue.W) > 0.99999f,
                        $"{channel.Target.BoneName} at {keyframe.Time}: W {keyframe.QuaternionValue.W}");
                }
                else if (channel.ChannelType is ImportedAnimationChannelType.TranslationX or ImportedAnimationChannelType.TranslationY or ImportedAnimationChannelType.TranslationZ)
                {
                    Assert.True(
                        MathF.Abs(keyframe.FloatValue) < 1e-5f,
                        $"{channel.Target.BoneName} {channel.ChannelType} at {keyframe.Time}: {keyframe.FloatValue}");
                }
            }
        }
    }

    [EmpireFact]
    public void SkinnedInfluencesAgreeOnTheSourceReferencePose()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var file = WarscapeWeightedMeshFile.Read(ReadBytes(fileSystem, Lod1Path), Lod1Path);
        var human = WarscapeWeightedReferences.For(fileSystem).Single(reference => reference.Family == "human");
        var tpose = ReadClip(fileSystem, TPosePath);

        var stored = Worlds(tpose, rotation => rotation);
        for (var bone = 0; bone < stored.Length; bone++)
        {
            Assert.True(
                Vector3.Distance(stored[bone].Translation, human.SourceWorlds[bone].Translation) < 1e-5f,
                $"bone {bone}: own pose {stored[bone].Translation}, reference {human.SourceWorlds[bone].Translation}");
        }

        var main = Disagreements(file, stored);
        var wxyz = Disagreements(file, Worlds(tpose, rotation => new Quaternion(rotation.Y, rotation.Z, rotation.W, rotation.X)));
        var conjugate = Disagreements(file, Worlds(tpose, Quaternion.Conjugate));
        _output.WriteLine($"[empire] influence disagreement over {main.Count} vertices: p99 {Percentile99(main):F4} m, max {main.Max():F4} m");
        _output.WriteLine($"[empire] control w,x,y,z read: p99 {Percentile99(wxyz):F4} m, max {wxyz.Max():F4} m");
        _output.WriteLine($"[empire] control conjugated: p99 {Percentile99(conjugate):F4} m, max {conjugate.Max():F4} m");

        Assert.NotEmpty(main);
        Assert.True(Percentile99(main) <= 0.02f, $"p99 {Percentile99(main)} m exceeds 0.02 m.");
        Assert.True(Percentile99(wxyz) > 0.25f, $"w,x,y,z control p99 {Percentile99(wxyz)} m does not exceed 0.25 m.");
        Assert.True(Percentile99(conjugate) > 0.25f, $"conjugate control p99 {Percentile99(conjugate)} m does not exceed 0.25 m.");
    }

    [EmpireFact]
    public void ImportedPosesPlaceHandAndWeaponOnTheReferenceSkeleton()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var human = WarscapeWeightedReferences.For(fileSystem).Single(reference => reference.Family == "human").Skeleton;
        var diagnostics = new ExternalImportDiagnostics();
        var idle = Import(fileSystem, IdlePath, diagnostics);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton");

        var positions = WorldPositions(idle, human, 0);
        AssertNear(new Vector3(0.097f, 0.269f, 1.021f), positions[BoneIndex(human, "LeftHand")], "LeftHand");
        AssertNear(new Vector3(0.107f, 0.180f, 1.346f), positions[BoneIndex(human, "Weapon1")], "Weapon1");
    }

    [EmpireFact]
    public void WalkCycleKeepsFeetOnTheirSidesAndMovesTheRootForward()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var human = WarscapeWeightedReferences.For(fileSystem).Single(reference => reference.Family == "human").Skeleton;
        var walk = Import(fileSystem, WalkPath, new ExternalImportDiagnostics());
        var frameCount = Keyframes(walk, "Hips", ImportedAnimationChannelType.TranslationX).Count;
        Assert.Equal(27, frameCount);

        var hips = BoneIndex(human, "Hips");
        var leftFoot = BoneIndex(human, "LeftFoot");
        var rightFoot = BoneIndex(human, "RightFoot");
        var head = BoneIndex(human, "Head");
        var frames = Enumerable.Range(0, frameCount).Select(frame => WorldPositions(walk, human, frame)).ToList();

        var travel = frames[^1][hips].X - frames[0][hips].X;
        for (var frame = 0; frame < frames.Count; frame++)
        {
            Assert.True(frames[frame][leftFoot].Y > 0, $"frame {frame}: LeftFoot Y {frames[frame][leftFoot].Y}");
            Assert.True(frames[frame][rightFoot].Y < 0, $"frame {frame}: RightFoot Y {frames[frame][rightFoot].Y}");
            Assert.True(frames[frame][head].Z > 1.5f, $"frame {frame}: Head Z {frames[frame][head].Z}");
        }

        var leftForward = frames.Count(frame => frame[leftFoot].X > frame[rightFoot].X);
        var rightForward = frames.Count(frame => frame[rightFoot].X > frame[leftFoot].X);
        Assert.True(leftForward > 0, "LeftFoot is never the forward-most foot.");
        Assert.True(rightForward > 0, "RightFoot is never the forward-most foot.");

        Assert.InRange(travel, 1.300f - 0.001f, 1.300f + 0.001f);
    }

    private static ImportedAnimation Import(FileSystem fileSystem, string path, ExternalImportDiagnostics diagnostics)
    {
        var animation = new WarscapeAnimationImporter(diagnostics).ImportAnimation(path, new AssetImportContext(fileSystem, null));
        Assert.NotNull(animation);
        return animation!;
    }

    /// <summary>
    /// World translation of every bone at a frame. Each local is offset * bind, chained through the reference
    /// skeleton's parents, as the runtime composes them.
    /// </summary>
    private static Vector3[] WorldPositions(ImportedAnimation animation, ImportedSkeleton skeleton, int frame)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < skeleton.Bones.Count; b++)
        {
            var bone = skeleton.Bones[b];
            var translation = new Vector3(
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationX)[frame].FloatValue,
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationY)[frame].FloatValue,
                Keyframes(animation, bone.Name, ImportedAnimationChannelType.TranslationZ)[frame].FloatValue);
            var rotation = Keyframes(animation, bone.Name, ImportedAnimationChannelType.Quaternion)[frame].QuaternionValue;
            var local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation) * bone.BindLocalMatrix;
            worlds[b] = bone.ParentIndex < 0 ? local : local * worlds[bone.ParentIndex];
        }

        return worlds.Select(world => world.Translation).ToArray();
    }

    private static int BoneIndex(ImportedSkeleton skeleton, string name)
    {
        var index = skeleton.Bones.ToList().FindIndex(bone => bone.Name == name);
        Assert.True(index >= 0, $"Skeleton '{skeleton.Name}' has no bone '{name}'.");
        return index;
    }

    private static IReadOnlyList<ImportedKeyframe> Keyframes(ImportedAnimation animation, string bone, ImportedAnimationChannelType type)
    {
        return animation.Channels.Single(channel => channel.Target.BoneName == bone && channel.ChannelType == type).Keyframes;
    }

    /// <summary>
    /// Frame 0 world matrix per bone of a clip, read directly from the file. The quaternion is passed through
    /// <paramref name="read"/> first, so the controls can read the stored order or conjugate it.
    /// </summary>
    private static Matrix4x4[] Worlds(AnimFile clip, Func<Quaternion, Quaternion> read)
    {
        var worlds = new Matrix4x4[clip.Bones.Count];
        for (var b = 0; b < worlds.Length; b++)
        {
            var pose = clip.GetLocalPose(0, b);
            var local = Matrix4x4.CreateFromQuaternion(read(pose.Rotation)) * Matrix4x4.CreateTranslation(pose.Translation);
            var parent = clip.Bones[b].ParentIndex;
            worlds[b] = parent < 0 ? local : local * worlds[parent];
        }

        return worlds;
    }

    /// <summary>
    /// For each vertex with at least two influences above weight 0.01: the largest distance from the first influence's
    /// posed position to the others' posed positions.
    /// </summary>
    private static List<float> Disagreements(WarscapeWeightedMeshFile file, Matrix4x4[] worlds)
    {
        var distances = new List<float>();
        foreach (var part in file.Parts)
        {
            foreach (var vertex in part.Vertices)
            {
                var predictions = vertex.Influences
                    .Where(influence => influence.Weight > 0.01f)
                    .Select(influence => Vector3.Transform(influence.Position, worlds[(int)influence.Joint]))
                    .ToList();
                if (predictions.Count < 2)
                {
                    continue;
                }

                distances.Add(predictions.Skip(1).Max(prediction => Vector3.Distance(predictions[0], prediction)));
            }
        }

        return distances;
    }

    private static float Percentile99(List<float> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        return sorted[(int)Math.Ceiling(0.99 * sorted.Count) - 1];
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, string bone)
    {
        Assert.True(
            MathF.Abs(actual.X - expected.X) <= PoseTolerance
            && MathF.Abs(actual.Y - expected.Y) <= PoseTolerance
            && MathF.Abs(actual.Z - expected.Z) <= PoseTolerance,
            $"{bone}: expected {expected}, actual {actual}");
    }

    private static AnimFile ReadClip(FileSystem fileSystem, string path)
    {
        using var stream = OpenEntry(fileSystem, path);
        return AnimFile.Read(stream, path);
    }

    private static byte[] ReadBytes(FileSystem fileSystem, string path)
    {
        using var stream = OpenEntry(fileSystem, path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static Stream OpenEntry(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        return entry.Open();
    }
}
