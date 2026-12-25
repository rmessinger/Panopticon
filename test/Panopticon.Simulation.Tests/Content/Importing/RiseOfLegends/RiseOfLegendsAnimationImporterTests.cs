#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free importer tests for the Rise of Legends BHA animation importer over wholly
/// synthetic in-memory fixtures: the three text catalog XML documents, synthetic target and
/// candidate-family BH3 model bytes, and synthetic BHA clip bytes. No installed game file
/// participates and no asset is committed. Coverage: the factory ROL_BHA registration with its
/// diagnostics wiring; the composite stance/seed/lod key over the three XML documents with
/// expected C1 channels; direct ImportStance choosing exactly the selector result; the
/// target-exact direct mapping; the target-mismatch fallback to a same-family exact source with
/// retargeting onto reordered target names; the no-exact-source topology_mismatch failure;
/// absent selected clips refused without sibling substitution; target_missing and
/// target_ambiguous propagation; malformed clips and models preserving path, unit, stance, and
/// the parser reason; invalid keys, unknown unit and stance, zero-total weights, invalid LOD,
/// and binary catalog XML failing without fallback; and bounded-skip diagnostics reported only
/// after a successful conversion. Expected channel values are independent hand-written literals.
/// </summary>
public sealed class RiseOfLegendsAnimationImporterTests
{
    private const string UnitGraphicsPath = RiseOfLegendsUnitCatalog.UnitGraphicsPath;
    private const string UnitMaterialsPath = RiseOfLegendsUnitCatalog.UnitMaterialsPath;
    private const string UnitSkeletonsPath = RiseOfLegendsUnitCatalog.UnitSkeletonsPath;

    private const string UnitKey = "SYNTH";

    // The clip family mirrors the measured install spelling: imp_musk_* clips against
    // imp_musk_lod_* sources, with a mismatching _lod candidate sorting before the exact source
    // and a topology-exact non-_lod decoy sorting before it too.
    private const string ModelDirectory = "art/units/synth";
    private const string TargetLodZeroPath = ModelDirectory + "/synth_lod_0.bh3";
    private const string TargetLodOnePath = ModelDirectory + "/synth_lod_1.bh3";
    private const string ExactTargetPath = ModelDirectory + "/exact_lod_0.bh3";
    private const string BrokenTargetPath = ModelDirectory + "/gimble_lod_0.bh3";
    private const string AmbiguousTargetPath = ModelDirectory + "/ambiguous_lod_0.bh3";
    private const string FamilySourcePath = ModelDirectory + "/imp_musk_lod_0.bh3";
    private const string DecoyMismatchLodPath = ModelDirectory + "/imp_000_lod_9.bh3";
    private const string DecoyMusketLodPath = ModelDirectory + "/imp_musk_musket_lod_0.bh3";
    private const string DecoyExactNoLodPath = ModelDirectory + "/imp_aaa_notlod.bh3";
    private const string ClipIdlePath = ModelDirectory + "/imp_musk_idle_1.bha";
    private const string StaticOnlyModelPath = ModelDirectory + "/static_only_lod_0.bh3";
    private const string StaticOnlyClipPath = ModelDirectory + "/static_only_idle.bha";
    private const string ClipWalkPath = ModelDirectory + "/imp_musk_walk_1.bha";

    private const float KeyDuration = 0.5f;

    // Hand-written per-track root-translation literals; every clip key carries an identity
    // rotation and a (x, 2, 3) translation so tests can name the imported clip by its values.
    private static readonly float[] IdleTranslations = { 10f, 11f, 12f };
    private static readonly float[] WalkTranslations = { 20f, 21f, 22f };

    private static readonly Quaternion StoredIdentity = new(0f, 0f, 0f, 1f);

    private const string UnitGraphicsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <UNITS>
            <UNIT type="SYNTH" scale="1.15">
              <MODEL file=".\art\units\synth\synth_lod_0.bh3"/>
              <SKELETON name="synth_skeleton"/>
              <LOD level="1">
                <MODEL file=".\art\units\synth\synth_lod_1.bh3"/>
                <SKELETON name="synth_skeleton"/>
              </LOD>
            </UNIT>
            <UNIT type="EXACT">
              <MODEL file=".\art\units\synth\exact_lod_0.bh3"/>
              <SKELETON name="synth_skeleton"/>
            </UNIT>
            <UNIT type="BROKENTARGET">
              <MODEL file=".\art\units\synth\gimble_lod_0.bh3"/>
              <SKELETON name="synth_skeleton"/>
            </UNIT>
            <UNIT type="AMBIGUOUS">
              <MODEL file=".\art\units\synth\ambiguous_lod_0.bh3"/>
              <SKELETON name="synth_skeleton"/>
            </UNIT>
          </UNITS>
        </ROOT>
        """;

    private const string UnitMaterialsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <MATERIALS>
          </MATERIALS>
        </ROOT>
        """;

    private const string UnitSkeletonsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <SKELETONS>
            <SKELETON name="synth_skeleton">
              <STANCEANIM anim="Idle">
                <ANIM file=".\art\units\synth\imp_musk_idle_1.bha"/>
              </STANCEANIM>
              <STANCEANIM anim="Walk">
                <ANIM file=".\art\units\synth\imp_musk_walk_1.bha" weight="8"/>
                <ANIM file=".\art\units\synth\imp_musk_idle_1.bha" weight="2"/>
              </STANCEANIM>
              <STANCEANIM anim="Empty">
              </STANCEANIM>
              <STANCEANIM anim="Zero">
                <ANIM file=".\art\units\synth\imp_musk_idle_1.bha" weight="0"/>
              </STANCEANIM>
            </SKELETON>
          </SKELETONS>
        </ROOT>
        """;

    [Fact]
    public void Factory_ResolvesRolBhaImporterAndWiresDiagnostics()
    {
        Assert.Equal("ROL_BHA", RiseOfLegendsAnimationImporter.FormatId);

        var diagnostics = new ExternalImportDiagnostics();
        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(
            RiseOfLegendsAnimationImporter.FormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, diagnostics),
            out var importer));
        Assert.IsType<RiseOfLegendsAnimationImporter>(importer);
        Assert.Equal(RiseOfLegendsAnimationImporter.FormatId, importer!.Id);

        // The factory-provided sink receives the diagnostics of the factory-provided importer.
        var fileSystem = CreateFixtureFileSystem();
        Assert.Null(importer.ImportAnimation("GHOST#stance=Idle", new AssetImportContext(fileSystem, null)));
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.UnitMissingReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal("GHOST", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);

        Assert.False(ExternalFormatFactory.TryCreateAnimationImporter(
            "NO_SUCH_FORMAT",
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var unregistered));
        Assert.Null(unregistered);
    }

    [Fact]
    public void ImportAnimation_CompositeKey_FallsBackToTheFamilySourceAndRetargets()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        // The SYNTH target branches (leg 1, arm 2) so its topology mismatches the chain clip;
        // the family source imp_musk_lod_0 carries the exact chain topology and retargets by
        // name onto the reordered target bones.
        var animation = importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal("SYNTH#Idle", animation!.Name);
        Assert.Equal(TimeSpan.FromTicks(5_000_000), animation.Duration);
        Assert.Equal(15, animation.Channels.Count);
        Assert.All(animation.Channels, channel => Assert.Equal(ImportedAnimationTargetKind.DirectIndex, channel.Target.Kind));

        // Root by position 0; arm (11) lands on target bone 2 unchanged, and leg (12) re-parents
        // from the source's arm chain onto the target root, so its key is re-derived as the
        // root-relative pose: offset = (W_leg * W_root^-1) * bind^-1 with the identity stored
        // quats and the fixture binds T(0,0,1), giving translation (23, 4, 7).
        Assert.Equal(10f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(11f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(23f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void ImportAnimation_CaseInsensitiveStance_UsesTheCanonicalName()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RiseOfLegendsAnimationImporter();

        var animation = importer.ImportAnimation(UnitKey + "#stance=idle", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Equal("SYNTH#Idle", animation!.Name);
    }

    [Fact]
    public void ImportAnimation_OptionalSeedImportsExactlyTheSelectedClip()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem, UnitKey);

        var choice = RiseOfLegendsStanceSelector.SelectClip(binding, "Walk", seed: 7);
        var expectedTranslation = choice.AnimationPath == ClipWalkPath ? 20f : 10f;

        var animation = importer.ImportAnimation(UnitKey + "#stance=Walk&seed=7", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal("SYNTH#Walk", animation!.Name);
        Assert.Equal(expectedTranslation, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void ImportAnimation_OptionalLodImportsTheSelectedTarget()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        // The LOD 1 target branches in the other order (arm 1, leg 2), so the channel target
        // indices prove SelectLod ran before the import. Leg re-parents onto the target root
        // here too (its source parent is arm), so its key is the re-derived root-relative
        // translation (23, 4, 7) instead of the raw 12.
        var animation = importer.ImportAnimation(UnitKey + "#stance=Idle&lod=1", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal("SYNTH#Idle", animation!.Name);
        Assert.Equal(11f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(23f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void ImportAnimation_CombinedSeedAndLod_ParseAndImport()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RiseOfLegendsAnimationImporter();

        var animation = importer.ImportAnimation(UnitKey + "#stance=Walk&seed=-3&lod=1", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Equal("SYNTH#Walk", animation!.Name);
        Assert.Equal(15, animation.Channels.Count);
    }

    [Fact]
    public void ImportStance_ChoosesExactlyTheSelectorChoiceAndRepeats()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RiseOfLegendsAnimationImporter();
        var binding = ResolveBinding(fileSystem, UnitKey);
        var context = new AssetImportContext(fileSystem, null);

        foreach (var seed in new[] { 0, 1, -1, 12345 })
        {
            var choice = RiseOfLegendsStanceSelector.SelectClip(binding, "Walk", seed);
            var expectedTranslation = choice.AnimationPath == ClipWalkPath ? 20f : 10f;

            var first = importer.ImportStance(binding, "Walk", seed, context);
            var second = importer.ImportStance(binding, "Walk", seed, context);

            Assert.NotNull(first);
            Assert.Equal("SYNTH#Walk", first!.Name);
            Assert.Equal(expectedTranslation, Channel(first, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);

            Assert.NotNull(second);
            Assert.Equal(first.Name, second!.Name);
            Assert.Equal(first.Duration, second.Duration);
            Assert.Equal(
                Channel(first, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue,
                Channel(second, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        }
    }

    [Fact]
    public void ImportAnimation_TargetExactSource_MapsDirectlyByPosition()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        // The EXACT target carries the clip's exact chain topology, so the target object itself
        // is the source and tracks map by preorder position onto the alpha/beta names.
        var animation = importer.ImportAnimation("EXACT#stance=Idle", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal("EXACT#Idle", animation!.Name);
        Assert.Equal(15, animation.Channels.Count);
        Assert.Equal(10f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(11f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(12f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void ImportAnimation_NoExactSource_ThrowsTargetTopologyMismatch()
    {
        var fileSystem = CreateFixtureFileSystem(includeFamilySource: false);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        // Only the mismatching imp_000_lod_9 candidate remains in the family: no exact source
        // exists, so the target's own mismatch is thrown before any channel exists.
        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));

        Assert.Equal(RiseOfLegendsAnimationImporter.TopologyMismatchReason, exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.TopologyMismatchReason, entry.Reason);
        Assert.Equal(ClipIdlePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportStance_StaticOnlyTarget_IsRefusedUnsupported_BeforeAnyClipWork()
    {
        var fileSystem = new MemoryFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);
        var binding = new RiseOfLegendsUnitBinding("LONE", StaticOnlyModelPath, null, 1f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Idle",
                [
                    new RiseOfLegendsStanceChoice(StaticOnlyClipPath, 1.0, 1, []),
                ]),
            ],
        };
        fileSystem.AddFile(StaticOnlyModelPath, OverLimitChainModel("b0", "b1", "b2", "b3", "b4"));
        fileSystem.AddFile(StaticOnlyClipPath, ChainClip([1f, 2f]));

        // The target over the blend limit imports static only and can never play the stance, so
        // the import refuses classified right after reading the target, before clip topology or
        // any source search, with no fallback and no ImportedAnimation.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(
            () => importer.ImportStance(binding, "Idle", seed: 1, new AssetImportContext(fileSystem, null)));

        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Unsupported, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, entry.Reason);
        Assert.Equal(StaticOnlyModelPath, entry.Path);
        Assert.Equal("LONE", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportStance_AbsentSelectedClip_ReturnsNullAssetMissingWithoutSubstitution()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);
        var binding = new RiseOfLegendsUnitBinding("LONE", ModelDirectory + "/absent_model.bh3", null, 1f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Shot",
                [
                    new RiseOfLegendsStanceChoice(ModelDirectory + "/gone.bha", 1.0, 1, []),
                ]),
            ],
        };

        // The selected clip is absent while the fixture still serves imp_musk_idle_1, and the
        // binding's model is absent too: the single clip asset_missing entry proves the refusal
        // happened before any model probing and without substituting an available sibling.
        Assert.Null(importer.ImportStance(binding, "Shot", seed: 5, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.AssetMissingReason, entry.Reason);
        Assert.Equal(ModelDirectory + "/gone.bha", entry.Path);
        Assert.Equal("LONE", entry.UnitKey);
        Assert.Equal("Shot", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_MatchedSourceMissingTarget_ThrowsTargetMissing()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        // The family source matches exactly, but the BROKENTARGET skeleton names gimble where
        // the source has arm: the converter's target_missing propagates, with no other source
        // tried.
        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation("BROKENTARGET#stance=Idle", new AssetImportContext(fileSystem, null)));

        Assert.Equal(RiseOfLegendsAnimationConverter.TargetMissingReason, exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetMissingReason, entry.Reason);
        Assert.Equal(ClipIdlePath, entry.Path);
        Assert.Equal("BROKENTARGET", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_MultipleTargetMatches_ThrowTargetAmbiguous()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation("AMBIGUOUS#stance=Idle", new AssetImportContext(fileSystem, null)));

        Assert.Equal(RiseOfLegendsAnimationConverter.TargetAmbiguousReason, exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetAmbiguousReason, entry.Reason);
        Assert.Equal(ClipIdlePath, entry.Path);
        Assert.Equal("AMBIGUOUS", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_MalformedClip_PreservesReasonPathUnitAndStance()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipIdlePath, new byte[] { 0x10, 0x00, 0x00, 0x00, 0x00, 0x00 });
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(exception.Reason, entry.Reason);
        Assert.Equal(ClipIdlePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_MalformedTargetModel_PreservesReasonPathUnitAndStance()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(TargetLodZeroPath, new byte[] { 0x10, 0x00, 0x00, 0x00, 0x00, 0x00 });
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(exception.Reason, entry.Reason);
        Assert.Equal(TargetLodZeroPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_IgnoredClipRecords_AreReportedAfterSuccess()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipIdlePath, ChainClip(IdleTranslations, rootExtraRecords: 1));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        var animation = importer.ImportAnimation("EXACT#stance=Idle", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal("records_past_key_count", entry.Reason);
        Assert.Equal(ClipIdlePath, entry.Path);
        Assert.Equal("EXACT", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_SkippedModelChunks_AreReportedAfterSuccess()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ExactTargetPath, ChainModelWithTrailingUnknownChunk("root$$$", "alpha", "beta"));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        var animation = importer.ImportAnimation("EXACT#stance=Idle", new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.ModelChunkSkippedReason, entry.Reason);
        Assert.Equal(ExactTargetPath, entry.Path);
        Assert.Equal("EXACT", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_FailedConversion_LeavesNoSuccessfulDiagnostics()
    {
        var fileSystem = CreateFixtureFileSystem(includeFamilySource: false);
        fileSystem.AddFile(ClipIdlePath, ChainClip(IdleTranslations, rootExtraRecords: 1));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));

        // The clip's ignored records must not appear beside the failed conversion.
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.TopologyMismatchReason, entry.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("nounit")]
    [InlineData(UnitKey + "#")]
    [InlineData("#stance=Idle")]
    [InlineData(UnitKey + "#stance=")]
    [InlineData(UnitKey + "#seed=1")]
    [InlineData(UnitKey + "#lod=1")]
    [InlineData(UnitKey + "#stance=Idle&bogus=1")]
    [InlineData(UnitKey + "#stance=Idle&seed=x")]
    [InlineData(UnitKey + "#stance=Idle&seed=")]
    [InlineData(UnitKey + "#stance=Idle&seed=1.5")]
    [InlineData(UnitKey + "#stance=Idle&lod=-1")]
    [InlineData(UnitKey + "#stance=Idle&lod=x")]
    [InlineData(UnitKey + "#stance=Idle&seed=1&seed=2")]
    [InlineData(UnitKey + "#stance=Idle&lod=1&lod=2")]
    [InlineData(UnitKey + "#stance=Idle&stance=Walk")]
    [InlineData(UnitKey + "#stance=Idle#extra")]
    [InlineData(UnitKey + "#stance=Idle&")]
    public void ImportAnimation_MalformedKey_ReturnsNullWithoutDiagnostics(string key)
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(key, new AssetImportContext(fileSystem, null)));
        Assert.Empty(diagnostics.Entries);
    }

    [Fact]
    public void ImportAnimation_UnknownUnit_FailsClassified()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation("GHOST#stance=Idle", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.UnitMissingReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal("GHOST", entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_UnusableUnitRow_ForwardsInvalidXmlAndReturnsNull()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, UnitGraphicsXml.Replace("scale=\"1.15\"", "scale=\"oops\""));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsUnitCatalog.InvalidXmlReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Null(entry.Slot);
    }

    [Fact]
    public void ImportAnimation_UnknownStance_FailsClassified()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#stance=Charge", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.StanceMissingReason, entry.Reason);
        Assert.Equal(TargetLodZeroPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Charge", entry.Slot);
    }

    [Theory]
    [InlineData("Empty")]
    [InlineData("Zero")]
    public void ImportAnimation_EmptyOrAllZeroStance_FailsClassified(string stance)
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#stance=" + stance, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.StanceMissingReason, entry.Reason);
        Assert.Equal(TargetLodZeroPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(stance, entry.Slot);
    }

    [Fact]
    public void ImportAnimation_UnknownLod_FailsClassifiedWithoutFallback()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#stance=Idle&lod=5", new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationImporter.LodInvalidReason, entry.Reason);
        Assert.Equal(TargetLodZeroPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Idle", entry.Slot);
    }

    [Fact]
    public void ImportAnimation_BinaryCatalogXml_ThrowsWithoutAssetSubstitution()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, new byte[] { 0x00, 0x01, 0x02 });
        var importer = new RiseOfLegendsAnimationImporter();

        // The catalog's strict text-only behavior is preserved: binary bxml content is refused,
        // never decoded and never worked around.
        Assert.Throws<InvalidDataException>(
            () => importer.ImportAnimation(UnitKey + "#stance=Idle", new AssetImportContext(fileSystem, null)));
    }

    [Fact]
    public void ImportStance_NullOrEmptyArguments_Throw()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RiseOfLegendsAnimationImporter();
        var binding = ResolveBinding(fileSystem, UnitKey);
        var context = new AssetImportContext(fileSystem, null);

        Assert.Throws<ArgumentNullException>(() => importer.ImportStance(null!, "Idle", 0, context));
        Assert.Throws<ArgumentNullException>(() => importer.ImportStance(binding, null!, 0, context));
        Assert.Throws<ArgumentException>(() => importer.ImportStance(binding, string.Empty, 0, context));
        Assert.Throws<ArgumentNullException>(() => importer.ImportStance(binding, "Idle", 0, null!));
        Assert.Throws<ArgumentNullException>(() => importer.ImportAnimation(null!, context));
        Assert.Throws<ArgumentNullException>(() => importer.ImportAnimation("SYNTH#stance=Idle", null!));
    }

    // ---- fixture helpers ---------------------------------------------------------------------

    private static MemoryFileSystem CreateFixtureFileSystem(bool includeFamilySource = true)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, UnitGraphicsXml);
        fileSystem.AddFile(UnitMaterialsPath, UnitMaterialsXml);
        fileSystem.AddFile(UnitSkeletonsPath, UnitSkeletonsXml);

        // Targets: the SYNTH LOD 0 and LOD 1 branches mismatch the chain clips in opposite name
        // orders; EXACT carries the exact chain topology; BROKENTARGET and AMBIGUOUS exercise
        // the converter's target failures after an exact family source is found.
        fileSystem.AddFile(TargetLodZeroPath, BranchModel("root $$$", "leg", "arm"));
        fileSystem.AddFile(TargetLodOnePath, BranchModel("root $$$", "arm", "leg"));
        fileSystem.AddFile(ExactTargetPath, ChainModel("root$$$", "alpha", "beta"));
        fileSystem.AddFile(BrokenTargetPath, BranchModel("root $$$", "leg", "gimble"));
        fileSystem.AddFile(AmbiguousTargetPath, BranchModel("root $$$", "arm", "arm"));

        // Candidate family: a mismatching _lod candidate sorting before the exact source, an
        // exact-topology decoy without _lod sorting before it too, and the musket prop.
        fileSystem.AddFile(DecoyMismatchLodPath, ChainModel("root$$$", "prop"));
        fileSystem.AddFile(DecoyExactNoLodPath, ChainModel("root$$$", "zap", "kap"));
        if (includeFamilySource)
        {
            fileSystem.AddFile(FamilySourcePath, ChainModel("root$$$", "arm", "leg"));
            fileSystem.AddFile(DecoyMusketLodPath, ChainModel("root$$$", "barrel"));
        }

        fileSystem.AddFile(ClipIdlePath, ChainClip(IdleTranslations));
        fileSystem.AddFile(ClipWalkPath, ChainClip(WalkTranslations));
        return fileSystem;
    }

    private static RiseOfLegendsUnitBinding ResolveBinding(MemoryFileSystem fileSystem, string unitKey)
    {
        var result = RiseOfLegendsUnitCatalog.LoadFromFileSystem(fileSystem).ResolveUnit(unitKey);
        Assert.NotNull(result.Binding);
        Assert.Empty(result.Diagnostics.Entries);
        return result.Binding!;
    }

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    // ---- synthetic BHA composition -----------------------------------------------------------

    /// <summary>
    /// A chain clip with one key per track: every track's key sum is the 0.5 s key duration, so
    /// the root timeline check passes, and each track names itself through its root translation
    /// literal.
    /// </summary>
    private static byte[] ChainClip(float[] translations, int rootExtraRecords = 0)
    {
        var track = Track(translations[^1], rootExtraRecords);
        for (var i = translations.Length - 2; i >= 0; i--)
        {
            track = Track(translations[i], 0, track);
        }

        return SyntheticBhaLegendsBuilder.Clip(track);
    }

    private static byte[] Track(float translationX, int extraRecords, params byte[][] childTracks)
    {
        var records = new byte[1 + extraRecords][];
        records[0] = SyntheticBhaLegendsBuilder.Key(KeyDuration, StoredIdentity, new Vector3(translationX, 2f, 3f), 1f);
        for (var i = 0; i < extraRecords; i++)
        {
            records[1 + i] = SyntheticBhaLegendsBuilder.Key(KeyDuration, StoredIdentity, Vector3.Zero, 1f);
        }

        var children = new byte[childTracks.Length + 1][];
        children[0] = SyntheticBhaLegendsBuilder.Keys(declaredKeyCount: 1, records);
        childTracks.CopyTo(children, 1);
        return SyntheticBhaLegendsBuilder.Track(children);
    }

    // ---- synthetic BH3 composition -----------------------------------------------------------

    private static byte[] ChainModel(params string[] names)
    {
        var node = BoneLeaf(names[^1], names.Length - 1);
        for (var i = names.Length - 2; i >= 0; i--)
        {
            node = SyntheticBh3LegendsBuilder.BoneNode(BoneRecord(names[i], i), node);
        }

        return SyntheticBh3LegendsBuilder.Model(Mesh(2 * names.Length), node);
    }

    private static byte[] BranchModel(params string[] names)
    {
        var children = new byte[names.Length][];
        children[0] = BoneRecord(names[0], 0);
        for (var i = 1; i < names.Length; i++)
        {
            children[i] = SyntheticBh3LegendsBuilder.BoneNode(BoneRecord(names[i], i));
        }

        return SyntheticBh3LegendsBuilder.Model(Mesh(2 * names.Length), SyntheticBh3LegendsBuilder.BoneNode(children));
    }

    private static byte[] ChainModelWithTrailingUnknownChunk(params string[] names)
    {
        var node = BoneLeaf(names[^1], names.Length - 1);
        for (var i = names.Length - 2; i >= 0; i--)
        {
            node = SyntheticBh3LegendsBuilder.BoneNode(BoneRecord(names[i], i), node);
        }

        return SyntheticBh3LegendsBuilder.Model(
            Mesh(2 * names.Length),
            node,
            SyntheticBh3LegendsBuilder.UnknownChunk(70, new byte[] { 0x5a, 0xa5 }));
    }

    private static byte[] BoneLeaf(string name, int index)
        => SyntheticBh3LegendsBuilder.BoneNode(BoneRecord(name, index));

    /// <summary>
    /// A chain whose five skin entries are each owned by one bone and all reference render
    /// vertex 0 with positive weights: over the four-bone blend limit, so the file imports
    /// static only.
    /// </summary>
    private static byte[] OverLimitChainModel(params string[] names)
    {
        var node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(names[^1], names.Length - 1, 1, StoredIdentity, new Vector3(0f, 0f, 1f), 1f, 0));
        for (var i = names.Length - 2; i >= 0; i--)
        {
            node = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(names[i], i, 1, StoredIdentity, new Vector3(0f, 0f, 1f), 1f, 0), node);
        }

        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk([new Vector3(0.5f, 0f, 0f), new Vector3(1.5f, 0f, 0f), new Vector3(2.5f, 0f, 0f), new Vector3(3.5f, 0f, 0f), new Vector3(4.5f, 0f, 0f)]),
            SyntheticBh3LegendsBuilder.NormalsChunk([new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f)]),
            SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f)]),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 0, 0),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk([0, 0, 0, 0, 0]),
            SyntheticBh3LegendsBuilder.SkinWeightChunk([0.2f, 0.2f, 0.2f, 0.2f, 0.2f]));
        return SyntheticBh3LegendsBuilder.Model(mesh, node);
    }

    private static byte[] BoneRecord(string name, int index)
        => SyntheticBh3LegendsBuilder.BoneRecord(name, 2 * index, 2, StoredIdentity, new Vector3(0f, 0f, 1f), 1f, 0);

    private static byte[] Mesh(int skinEntryCount)
    {
        var positions = new Vector3[skinEntryCount];
        var normals = new Vector3[skinEntryCount];
        var textureCoordinates = new Vector2[skinEntryCount];
        for (var i = 0; i < skinEntryCount; i++)
        {
            positions[i] = new Vector3(i + 0.5f, -i - 1.5f, (2 * i) - 3f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - (i * 0.125f));
        }

        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(positions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(textureCoordinates),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0, 2, 1));
    }
}
