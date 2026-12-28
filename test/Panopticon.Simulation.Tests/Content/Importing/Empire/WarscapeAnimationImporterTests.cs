using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Synthetic checks for the EMPIRE and NAPOLEON frame-rate-first <c>.anim</c> importer. Install-free.
/// Channels are offsets on the bind, so the tests compose offset * bind as the runtime does.
/// </summary>
public sealed class WarscapeAnimationImporterTests
{
    private const string ClipPath = "animations/men/test/chain.anim";
    private const string ReferencePath = "animations/reference/tpose.anim";
    private const float Tolerance = 1e-4f;

    private static readonly (string Name, int Parent)[] ChainBones =
    {
        ("Hips", -1),
        ("Spine", 0),
        ("Head", 1),
    };

    [Fact]
    public void FrameRateFirstClipBindsToReferenceAndKeepsAuthoredPose()
    {
        var frames = AuthoredFrames();
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, WarscapeAnimBuilder.Build(ChainBones, frames));
        fileSystem.AddFile(ReferencePath, WarscapeAnimBuilder.Build(ChainBones, ReferenceFrames()));
        var diagnostics = new ExternalImportDiagnostics();

        var animation = new WarscapeAnimationImporter(diagnostics)
            .ImportAnimation(ClipPath, new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        var bind = WarscapeWeightedReferences.For(fileSystem).Single().Skeleton;
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton");
        Assert.Equal(12, animation!.Channels.Count);
        for (var b = 0; b < ChainBones.Length; b++)
        {
            var bone = ChainBones[b].Name;
            var times = Keyframes(animation, bone, ImportedAnimationChannelType.TranslationX).Select(keyframe => keyframe.Time).ToList();
            Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(1 / 20.0), TimeSpan.FromSeconds(2 / 20.0) }, times);
        }

        AssertAuthoredPose(animation!, bind, frames);
    }

    [Fact]
    public void WithoutReferenceBindsToOwnFrameZeroAndRecordsIt()
    {
        var diagnostics = new ExternalImportDiagnostics();

        var animation = Import(WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames()), diagnostics, withReference: false);

        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton" && entry.Status == ExternalImportStatus.ImportedWithDiagnostics);
        var translation = KeyframePose(animation, "Spine", 0);
        Assert.InRange(translation.Translation.Length(), 0.0f, Tolerance);
        Assert.InRange(MathF.Abs(translation.Rotation.W), 1.0f - Tolerance, 1.0f);
    }

    [Fact]
    public void PartialReferenceBindsByNameAndKeepsOffsetsRelativeToIt()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames()));
        fileSystem.AddFile(ReferencePath, WarscapeAnimBuilder.Build(ReferenceBones, ReferenceFramesWithExtraBone()));
        var diagnostics = new ExternalImportDiagnostics();

        var animation = new WarscapeAnimationImporter(diagnostics)
            .ImportAnimation(ClipPath, new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        var partial = Assert.Single(diagnostics.Entries, entry => entry.Reason == "partial_reference_skeleton");
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, partial.Status);
        Assert.Equal("human: Weapon3", partial.Slot);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton");
        var bind = WarscapeWeightedReferences.For(fileSystem).Single().Skeleton;
        Assert.Equal(ReferenceBones.Length, bind.Bones.Count);
        AssertAuthoredPose(animation!, bind, AuthoredFrames());

        // The clip's frame 0 differs from the reference bind, so the stored offsets are not identity.
        var spine = KeyframePose(animation!, "Spine", 0);
        Assert.True(spine.Translation.Length() > 1e-2f, $"Spine offset at frame 0 is {spine.Translation}.");
    }

    [Fact]
    public void ParentNameMismatchBindsToOwnFrameZero()
    {
        // The reference holds every clip bone by name, but Head's parent is Hips there and Spine in the clip.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames()));
        fileSystem.AddFile(ReferencePath, WarscapeAnimBuilder.Build(
            new[] { ("Hips", -1), ("Spine", 0), ("Head", 0), ("Weapon3", 2) },
            ReferenceFramesWithExtraBone()));
        var diagnostics = new ExternalImportDiagnostics();

        var animation = new WarscapeAnimationImporter(diagnostics)
            .ImportAnimation(ClipPath, new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "no_reference_skeleton");
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "partial_reference_skeleton");
        foreach (var bone in ChainBones)
        {
            var pose = KeyframePose(animation!, bone.Name, 0);
            Assert.InRange(pose.Translation.Length(), 0.0f, Tolerance);
            Assert.InRange(MathF.Abs(pose.Rotation.W), 1.0f - Tolerance, 1.0f);
        }
    }

    [Fact]
    public void ParentCycleIsInvalidData()
    {
        var bytes = WarscapeAnimBuilder.Build(new[] { ("A", -1), ("B", 2), ("C", 1) }, AuthoredFrames());

        var exception = Assert.Throws<InvalidDataException>(() => Import(bytes));

        Assert.Contains("cycle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParentOutOfRangeIsInvalidData()
    {
        var bytes = WarscapeAnimBuilder.Build(new[] { ("A", -1), ("B", 5) }, AuthoredFrames());

        Assert.Throws<InvalidDataException>(() => Import(bytes));
    }

    [Fact]
    public void TruncatedFileIsInvalidData()
    {
        var bytes = WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames());

        var exception = Assert.Throws<InvalidDataException>(() => Import(WarscapeAnimBuilder.Truncate(bytes, bytes.Length - 8)));

        Assert.Contains("unrecognised_layout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidQuaternionLengthsAreInvalidData()
    {
        foreach (var rotation in new[] { Quaternion.Zero, new Quaternion(0, 0, 0, 2) })
        {
            var frames = new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>
            {
                new[] { (Vector3.Zero, rotation), (Vector3.Zero, Quaternion.Identity), (Vector3.Zero, Quaternion.Identity) },
            };
            var bytes = WarscapeAnimBuilder.Build(ChainBones, frames);

            var exception = Assert.Throws<InvalidDataException>(() => Import(bytes));

            Assert.Contains("invalid_quaternion", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ZeroBonesIsNotSupported()
    {
        var frames = new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>
        {
            Array.Empty<(Vector3 Translation, Quaternion Rotation)>(),
            Array.Empty<(Vector3 Translation, Quaternion Rotation)>(),
        };
        var bytes = WarscapeAnimBuilder.Build(Array.Empty<(string Name, int Parent)>(), frames);

        var exception = Assert.Throws<NotSupportedException>(() => Import(bytes));

        Assert.Contains("no_bones", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ZeroFramesIsInvalidData()
    {
        var bytes = WarscapeAnimBuilder.Build(ChainBones, Array.Empty<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>());

        var exception = Assert.Throws<InvalidDataException>(() => Import(bytes));

        Assert.Contains("zero frames", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsurdCountsFailQuickly()
    {
        var events = new List<IReadOnlyList<string>> { new[] { "hit" } };
        var cases = new[]
        {
            WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), boneCountField: uint.MaxValue),
            WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), frameCountField: uint.MaxValue),
            WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), events: events, eventCountField: uint.MaxValue),
        };

        var clock = Stopwatch.StartNew();
        foreach (var bytes in cases)
        {
            Assert.Throws<InvalidDataException>(() => Import(bytes));
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Absurd counts took {clock.Elapsed}.");
    }

    [Theory]
    [InlineData("translation")]
    [InlineData("rotation")]
    [InlineData("frame_rate")]
    [InlineData("duration")]
    public void NonFiniteValuesAreInvalidData(string field)
    {
        var frames = AuthoredFrames();
        var bytes = field switch
        {
            "translation" => WarscapeAnimBuilder.Build(ChainBones, Replace(frames, 1, 0, (new Vector3(float.NaN, 0, 0), Quaternion.Identity))),
            "rotation" => WarscapeAnimBuilder.Build(ChainBones, Replace(frames, 1, 0, (Vector3.Zero, new Quaternion(float.PositiveInfinity, 0, 0, 1)))),
            "frame_rate" => WarscapeAnimBuilder.Build(ChainBones, frames, frameRate: float.NaN, duration: 0.1f),
            _ => WarscapeAnimBuilder.Build(ChainBones, frames, duration: float.PositiveInfinity),
        };

        var exception = Assert.Throws<InvalidDataException>(() => Import(bytes));

        Assert.Contains("non_finite", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PosedRecordLayoutsAreNotSupportedAndNameTheLayout()
    {
        var records28 = WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), layout: WarscapeAnimLayoutKind.Records28);
        var noNames = WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), layout: WarscapeAnimLayoutKind.NoBoneNames);

        var posed = Assert.Throws<NotSupportedException>(() => Import(records28));
        var unnamed = Assert.Throws<NotSupportedException>(() => Import(noNames));

        Assert.Contains("records_28_byte", posed.Message, StringComparison.Ordinal);
        Assert.Contains("no_bone_names", unnamed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionOneIsNotSupported()
    {
        var bytes = WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), layout: WarscapeAnimLayoutKind.Records28, version: 1);

        var exception = Assert.Throws<NotSupportedException>(() => Import(bytes));

        Assert.Contains("version_1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FactoryCreatesWarscapeImporterAndKeepsShogunAnimationImporter()
    {
        var options = new ExternalImporterOptions(GltfImportOptions.Default, null, null);

        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter("WARSCAPE_ANIM", options, out var warscape));
        Assert.IsType<WarscapeAnimationImporter>(warscape);
        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter("ANIM", options, out var shogun));
        Assert.IsType<Shogun2AnimationImporter>(shogun);
    }

    [Fact]
    public void FrameVectorAndEventDiagnosticsAreRecorded()
    {
        var events = new List<IReadOnlyList<string>>
        {
            new[] { "hit", "x" },
            new[] { "step" },
            new[] { "hit" },
        };
        var diagnostics = new ExternalImportDiagnostics();

        Import(WarscapeAnimBuilder.Build(ChainBones, AuthoredFrames(), events: events), diagnostics);

        var unused = diagnostics.Entries.Single(entry => entry.Reason == "frame_vector_unused");
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, unused.Status);
        Assert.Equal("3 bones x 3 frames x 3 f32", unused.Slot);
        var eventsUnused = diagnostics.Entries.Single(entry => entry.Reason == "events_unused");
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, eventsUnused.Status);
        Assert.Equal("hit, step", eventsUnused.Slot);
    }

    private static void AssertAuthoredPose(
        ImportedAnimation animation,
        ImportedSkeleton bind,
        List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames)
    {
        var clipBones = frames[0].Count;
        for (var f = 0; f < frames.Count; f++)
        {
            for (var b = 0; b < clipBones; b++)
            {
                var (translation, rotation) = KeyframePose(animation, ChainBones[b].Name, f);
                var runtime = Matrix4x4.CreateFromQuaternion(rotation)
                    * Matrix4x4.CreateTranslation(translation)
                    * bind.Bones[b].BindLocalMatrix;
                var authored = frames[f][b];

                AssertVector(ToEngine(authored.Translation), runtime.Translation, $"frame {f} bone {b} translation");
                var runtimeRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(runtime));
                foreach (var sample in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, new Vector3(1, 2, 3) })
                {
                    AssertVector(
                        ToEngine(Vector3.Transform(sample, authored.Rotation)),
                        Vector3.Transform(ToEngine(sample), runtimeRotation),
                        $"frame {f} bone {b} rotation of {sample}");
                }
            }
        }
    }

    private static ImportedAnimation Import(byte[] clip, ExternalImportDiagnostics? diagnostics = null, bool withReference = true)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, clip);
        if (withReference)
        {
            fileSystem.AddFile(ReferencePath, WarscapeAnimBuilder.Build(ChainBones, ReferenceFrames()));
        }

        var animation = new WarscapeAnimationImporter(diagnostics).ImportAnimation(ClipPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(animation);
        return animation!;
    }

    private static List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> AuthoredFrames()
    {
        var frames = new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>();
        for (var f = 0; f < 3; f++)
        {
            var frame = new List<(Vector3 Translation, Quaternion Rotation)>();
            for (var b = 0; b < ChainBones.Length; b++)
            {
                var rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(
                    0.3f * (b + 1) + 0.2f * f,
                    (0.1f * b) - (0.15f * f),
                    (0.25f * (b + 2)) - (0.1f * f)));
                var translation = new Vector3(0.5f * b + 0.1f * f, 1.0f + 0.25f * b, -0.75f * b + 0.3f * f);
                frame.Add((translation, rotation));
            }

            frames.Add(frame);
        }

        return frames;
    }

    private static List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> ReferenceFrames()
    {
        return new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>
        {
            new[]
            {
                (new Vector3(0.0f, 0.9f, 0.0f), Quaternion.Identity),
                (new Vector3(0.0f, 0.2f, 0.0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f)),
                (new Vector3(0.0f, 0.3f, 0.0f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.2f)),
            },
        };
    }

    private static readonly (string Name, int Parent)[] ReferenceBones =
    {
        ("Hips", -1),
        ("Spine", 0),
        ("Head", 1),
        ("Weapon3", 2),
    };

    private static List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> ReferenceFramesWithExtraBone()
    {
        var frame = ReferenceFrames()[0].ToList();
        frame.Add((new Vector3(0.0f, 0.1f, 0.2f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f)));
        return new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> { frame };
    }

    private static List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> Replace(
        List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames,
        int frame,
        int bone,
        (Vector3 Translation, Quaternion Rotation) value)
    {
        var copy = frames.Select(f => (IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>)f.ToList()).ToList();
        var edited = copy[frame].ToList();
        edited[bone] = value;
        copy[frame] = edited;
        return copy;
    }

    private static (Vector3 Translation, Quaternion Rotation) KeyframePose(ImportedAnimation animation, string bone, int frame)
    {
        var translation = new Vector3(
            Keyframes(animation, bone, ImportedAnimationChannelType.TranslationX)[frame].FloatValue,
            Keyframes(animation, bone, ImportedAnimationChannelType.TranslationY)[frame].FloatValue,
            Keyframes(animation, bone, ImportedAnimationChannelType.TranslationZ)[frame].FloatValue);
        var rotation = Keyframes(animation, bone, ImportedAnimationChannelType.Quaternion)[frame].QuaternionValue;
        return (translation, rotation);
    }

    private static IReadOnlyList<ImportedKeyframe> Keyframes(ImportedAnimation animation, string bone, ImportedAnimationChannelType type)
    {
        return animation.Channels.Single(c => c.Target.BoneName == bone && c.ChannelType == type).Keyframes;
    }

    /// <summary>Source to engine axis map: (x, y, z) to (z, -x, y), as <see cref="Shogun2AxisSystem"/> defines it.</summary>
    private static Vector3 ToEngine(Vector3 source)
    {
        return new Vector3(source.Z, -source.X, source.Y);
    }

    private static void AssertVector(Vector3 expected, Vector3 actual, string what)
    {
        Assert.True(
            Vector3.Distance(expected, actual) <= Tolerance,
            $"{what}: expected {expected}, actual {actual}");
    }
}
