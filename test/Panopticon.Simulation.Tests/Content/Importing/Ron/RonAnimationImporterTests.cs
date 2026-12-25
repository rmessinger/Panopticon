#nullable enable

using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Ron;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Install-free importer tests for the Rise of Nations BHA animation importer over wholly
/// synthetic in-memory fixtures: synthetic unit_graphics.xml / anim_graphics.xml, synthetic BH3
/// model bytes, and synthetic BHA clip bytes. No installed game file participates and no asset is
/// committed. Coverage: the factory RON_BHA registration with its diagnostics wiring; the
/// composite unit-and-slot key; a valid named slot end to end with the XML scale composed exactly
/// once through the root bind; missing, unresolved, and colliding slot and asset states refused
/// without any re-probe; duplicated slot entries refused as ambiguous before any asset read; the
/// clip's ignored records reported only after a successful conversion; topology mismatch and
/// malformed clips classified with path, unit, and slot and their parser reason preserved; and
/// exact slot-name matching with no prefix inference. Expected local poses are derived in this
/// file from the stored source values, separately from the importer and the converter.
/// </summary>
public sealed class RonAnimationImporterTests
{
    private const string UnitKey = "SYNTH-UNIT";
    private const string ModelPath = "art/synthetic_model.bh3";
    private const string TexturePath = "art/synthetic_texture.tga";
    private const string ClipPath = "art/clips/synthetic_clip.bha";
    private const string Slot = "CHAR_DEFAULT";
    private const string SymbolicName = "Synthetic Default";
    private const string UnitGraphicsPath = "Data/unit_graphics.xml";

    // Hand-written literal of RonModelImporter.RonToEngineScale, kept here so a changed constant
    // fails these tests instead of silently passing.
    private const float CalibrationScale = 0.103404f;

    // Rotated root bind: 90 degrees about Z, with a non-axis translation; the child bind is 30
    // degrees about X with its own translation. Both are literals composed independently of the
    // importer, the converter, and the reader.
    private static readonly Quaternion RootBindStored = new(0f, 0f, 0.70710678f, 0.70710678f);
    private static readonly Vector3 RootBindTranslation = new(3f, -2f, 5f);
    private static readonly Quaternion ChildBindStored = new(0.25881905f, 0f, 0f, 0.96592583f);
    private static readonly Vector3 ChildBindTranslation = new(1f, 2f, 0f);

    // One key per track: durations 0.5 and 0.5, so the root and child sums agree and the clip
    // duration is 0.5 s.
    private static readonly KeySpec[] RootKeys =
        { new(0.5f, Quaternion.Identity, new Vector3(2f, -1f, 0.5f)) };

    private static readonly KeySpec[] ChildKeys =
        { new(0.5f, Quaternion.Identity, Vector3.Zero) };

    private const string UnitGraphicsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <UNITS>
            <UNIT name="SYNTH-UNIT" model=".\art\synthetic_model.bh3" texture=".\art\synthetic_texture.tga" scale="1.15">
              <ANIM name="CHAR_DEFAULT" file="Synthetic Default"/>
            </UNIT>
          </UNITS>
        </ROOT>
        """;

    private const string AnimGraphicsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <ANIMATIONS>
            <LOOPING>
              <ANIM name="Synthetic Default" file=".\art\clips\synthetic_clip.bha"/>
            </LOOPING>
          </ANIMATIONS>
        </ROOT>
        """;

    [Fact]
    public void Factory_ResolvesRonBhaImporterAndWiresDiagnostics()
    {
        Assert.Equal("RON_BHA", RonAnimationImporter.FormatId);

        var diagnostics = new ExternalImportDiagnostics();
        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(
            RonAnimationImporter.FormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, diagnostics),
            out var importer));
        Assert.IsType<RonAnimationImporter>(importer);
        Assert.Equal(RonAnimationImporter.FormatId, importer!.Id);

        // The factory-provided sink receives the diagnostics of the factory-provided importer.
        var fileSystem = CreateFixtureFileSystem();
        Assert.Null(importer.ImportAnimation("GHOST-UNIT#slot=" + Slot, new AssetImportContext(fileSystem, null)));
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.UnitMissingReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal("GHOST-UNIT", entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);

        Assert.False(ExternalFormatFactory.TryCreateAnimationImporter(
            "NO_SUCH_FORMAT",
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var unregistered));
        Assert.Null(unregistered);
    }

    [Fact]
    public void ImportSlot_ValidSlot_ConvertsAfterTopologyValidationWithBoundScale()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        var animation = importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal(Slot, animation!.Name);
        Assert.Equal(TimeSpan.FromSeconds(0.5), animation.Duration);

        // Two bones, four channels each, every channel direct-indexed.
        Assert.Equal(8, animation.Channels.Count);
        Assert.All(animation.Channels, channel => Assert.Equal(ImportedAnimationTargetKind.DirectIndex, channel.Target.Kind));
        Assert.Equal(2, animation.Channels.Select(channel => channel.Target.DirectIndex).Distinct().Count());

        // The root channel keeps the raw stored translation: the calibration rides the root bind
        // only, never the channel.
        Assert.Equal(RootKeys[0].Translation, OffsetTranslation(animation, bone: 0, keyIndex: 0));
    }

    [Fact]
    public void ImportSlot_ComposesBindingScaleExactlyOnceThroughTheRootBind()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RonAnimationImporter();
        var binding = ResolveBinding(fileSystem);

        var animation = importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null));
        Assert.NotNull(animation);

        // Composing the imported offset with the bound root, as the runtime does
        // (AnimatedOffset.Matrix * bind.Matrix), must reproduce the derived local pose with the
        // XML scale times the calibration applied exactly once. A wrong scale on either side
        // cannot satisfy this matrix.
        var rootScale = 1.15f * CalibrationScale;
        var bindRotation = Quaternion.Conjugate(RootBindStored);
        var composed = ComposeOffsetWithBind(
            animation!, bone: 0, keyIndex: 0, RootBindTranslation * rootScale, bindRotation, rootScale);

        var offsetRotation = Quaternion.Conjugate(Quaternion.Normalize(RootKeys[0].Rotation));
        var localRotation = bindRotation * offsetRotation;
        var localTranslation = rootScale * Vector3.Transform(RootKeys[0].Translation, bindRotation)
            + RootBindTranslation * rootScale;
        var expected = Matrix4x4.CreateScale(rootScale)
            * Matrix4x4.CreateFromQuaternion(localRotation)
            * Matrix4x4.CreateTranslation(localTranslation);

        AssertMatrixClose(expected, composed);
    }

    [Fact]
    public void ImportSlot_AbsentSlot_FailsClassifiedWithoutAnyImport()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        // Exact Ordinal slot matching only: neither an unlisted name nor a case variant imports,
        // and the CHAR_ prefix is never inferred from the requested name.
        Assert.Null(importer.ImportSlot(binding, "CHAR_ABSENT", new AssetImportContext(fileSystem, null)));
        Assert.Null(importer.ImportSlot(binding, "char_default", new AssetImportContext(fileSystem, null)));

        Assert.Equal(2, diagnostics.Entries.Count);
        Assert.All(diagnostics.Entries, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(diagnostics.Entries, entry => Assert.Equal(RonAnimationImporter.SlotMissingReason, entry.Reason));
        Assert.All(diagnostics.Entries, entry => Assert.Equal(UnitKey, entry.UnitKey));
        Assert.Equal(ModelPath, diagnostics.Entries[0].Path);
        Assert.Equal("CHAR_ABSENT", diagnostics.Entries[0].Slot);
        Assert.Equal("char_default", diagnostics.Entries[1].Slot);
    }

    [Fact]
    public void ImportSlot_UnresolvedSymbolicRow_FailsWithoutGuessingAClipPath()
    {
        // The clip file exists under the symbolic row's obvious path, but the binding carries no
        // resolved clip: the importer must refuse, not re-derive a path from the symbolic name.
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile("art/clips/no_such_row.bha", TwoTrackClip());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = Binding(new RonAnimSlotBinding(Slot, "No Such Row", ClipPath: null, ResolvedClipPath: null));

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.AnimationUnresolvedReason, entry.Reason);
        Assert.Equal("No Such Row", entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_UnresolvedClipAsset_FailsWithoutReopeningTheResolvedPath()
    {
        // The clip file is present in the import file system, but the binding carries no resolved
        // clip path (the catalog saw it missing or colliding): the importer refuses instead of
        // silently picking a file.
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = Binding(new RonAnimSlotBinding(Slot, SymbolicName, ClipPath, ResolvedClipPath: null));

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.AssetUnresolvedReason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_UnresolvedModel_FailsWithoutReopeningTheResolvedPath()
    {
        // The model file is present in the import file system, but the binding carries no
        // resolved model path: the importer refuses instead of silently picking a file.
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = new RonUnitBinding(
            UnitKey,
            ModelPath,
            ResolvedModelPath: null,
            TexturePath,
            ResolvedTexturePath: TexturePath,
            1.15f,
            Skeleton: null,
            new[] { new RonAnimSlotBinding(Slot, SymbolicName, ClipPath, ClipPath) },
            BoundingVolumes: null,
            Events: []);

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.AssetUnresolvedReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_ResolvedModelMissingFromFileSystem_FailsAssetMissing()
    {
        // The binding is fully resolved, but the import file system does not carry the file: a
        // classified missing asset, not an unresolved-binding refusal.
        var fileSystem = new MemoryFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = Binding(new RonAnimSlotBinding(Slot, SymbolicName, ClipPath, ClipPath));

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonModelImporter.AssetMissingReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_ResolvedClipMissingFromFileSystem_FailsAssetMissing()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, TwoBoneModel());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = Binding(new RonAnimSlotBinding(Slot, SymbolicName, ClipPath, ClipPath));

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonModelImporter.AssetMissingReason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_TopologyMismatch_ThrowsClassifiedWithUnitAndSlot()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipPath, ThreeTrackClip());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        Assert.Equal("topology_mismatch", exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(exception.Reason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_MalformedClip_ThrowsClassifiedPreservingTheParserReason()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipPath, new byte[] { 0x10, 0x00, 0x00, 0x00, 0x00, 0x00 });
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(exception.Reason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_DuplicateSlotEntries_FailAsAmbiguousWithoutReadingAnyAsset()
    {
        // Two entries carry the same slot name under different symbolic rows, and their resolved
        // paths name files that do not exist: any read attempt would surface as a second
        // asset_missing entry, so the single slot_ambiguous entry proves the refusal happens
        // before any asset is read.
        var fileSystem = new MemoryFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = Binding(
            new RonAnimSlotBinding(Slot, "First Row", ClipPath, ClipPath),
            new RonAnimSlotBinding(Slot, "Second Row", "art/clips/other.bha", "art/clips/other.bha"));

        Assert.Null(importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.SlotAmbiguousReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportAnimation_DuplicateSlotRows_FailAsAmbiguousThroughTheCompositeKey()
    {
        // The catalog keeps every CHAR_* row, so two UNIT rows naming the same slot arrive as a
        // duplicated binding entry and the composite-key path refuses the slot as ambiguous.
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, UnitGraphicsXml.Replace(
            "<ANIM name=\"CHAR_DEFAULT\" file=\"Synthetic Default\"/>",
            "<ANIM name=\"CHAR_DEFAULT\" file=\"Synthetic Default\"/>" +
            "<ANIM name=\"CHAR_DEFAULT\" file=\"Synthetic Alternate\"/>"));
        fileSystem.AddFile("Data/anim_graphics.xml", AnimGraphicsXml.Replace(
            "<ANIM name=\"Synthetic Default\" file=\".\\art\\clips\\synthetic_clip.bha\"/>",
            "<ANIM name=\"Synthetic Default\" file=\".\\art\\clips\\synthetic_clip.bha\"/>" +
            "<ANIM name=\"Synthetic Alternate\" file=\".\\art\\clips\\alt_clip.bha\"/>"));
        fileSystem.AddFile("art/clips/alt_clip.bha", TwoTrackClip());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#slot=" + Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.SlotAmbiguousReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_ExtraRecordsWithMismatchedTopology_ReportsOnlyTheFailure()
    {
        // The clip carries both ignored records and a topology mismatch: the failed conversion
        // must leave only the Failed entry, never the successful-outcome records diagnostic.
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipPath, ThreeTrackClip(rootExtraRecords: 1));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null)));

        Assert.Equal("topology_mismatch", exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(exception.Reason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportSlot_IgnoredClipRecords_AreReportedWithUnitAndSlot()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(ClipPath, TwoTrackClip(rootExtraRecords: 1));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);
        var binding = ResolveBinding(fileSystem);

        var animation = importer.ImportSlot(binding, Slot, new AssetImportContext(fileSystem, null));

        // The clip still converts; the ignored records past the declared key count are reported
        // once the conversion has succeeded.
        Assert.NotNull(animation);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal("records_past_key_count", entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportAnimation_CompositeKey_ImportsTheNamedSlotEndToEnd()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        var animation = importer.ImportAnimation(UnitKey + "#slot=" + Slot, new AssetImportContext(fileSystem, null));

        Assert.NotNull(animation);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal(Slot, animation!.Name);
        Assert.Equal(TimeSpan.FromSeconds(0.5), animation.Duration);
        Assert.Equal(8, animation.Channels.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("nounit")]
    [InlineData(UnitKey + "#")]
    [InlineData("#slot=" + Slot)]
    [InlineData(UnitKey + "#bha=clip")]
    [InlineData(UnitKey + "#slot=" + Slot + "#extra")]
    [InlineData(UnitKey + "#slot=")]
    public void ImportAnimation_MalformedKey_ReturnsNullWithoutDiagnostics(string key)
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(key, new AssetImportContext(fileSystem, null)));
        Assert.Empty(diagnostics.Entries);
    }

    [Fact]
    public void ImportAnimation_UnknownUnit_FailsClassified()
    {
        var fileSystem = CreateFixtureFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation("GHOST-UNIT#slot=" + Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonAnimationImporter.UnitMissingReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal("GHOST-UNIT", entry.UnitKey);
        Assert.Equal(Slot, entry.Slot);
    }

    [Fact]
    public void ImportAnimation_MissingModel_ForwardsResolveDiagnosticsAndRefusesTheSlot()
    {
        var fileSystem = CreateFixtureFileSystem(includeModel: false);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#slot=" + Slot, new AssetImportContext(fileSystem, null)));

        Assert.Equal(2, diagnostics.Entries.Count);

        // The catalog's resolve diagnostic arrives first with its own classification.
        var forwarded = diagnostics.Entries[0];
        Assert.Equal(ExternalImportStatus.Failed, forwarded.Status);
        Assert.Equal(RonUnitCatalog.AssetMissingReason, forwarded.Reason);
        Assert.Equal(ModelPath, forwarded.Path);
        Assert.Equal(UnitKey, forwarded.UnitKey);
        Assert.Null(forwarded.Slot);

        // The importer's own refusal names the slot it was asked for.
        var refused = diagnostics.Entries[1];
        Assert.Equal(ExternalImportStatus.Failed, refused.Status);
        Assert.Equal(RonAnimationImporter.AssetUnresolvedReason, refused.Reason);
        Assert.Equal(ModelPath, refused.Path);
        Assert.Equal(UnitKey, refused.UnitKey);
        Assert.Equal(Slot, refused.Slot);
    }

    [Fact]
    public void ImportAnimation_CollidedModel_ForwardsCollisionDiagnosticsAndRefusesTheSlot()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile("art/SYNTHETIC_MODEL.BH3", TwoBoneModel());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#slot=" + Slot, new AssetImportContext(fileSystem, null)));

        var collisions = diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.CaseCollisionReason)
            .ToList();
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(collisions, entry => Assert.Equal(UnitKey, entry.UnitKey));
        Assert.Contains("art/synthetic_model.bh3", collisions.Select(entry => entry.Path));
        Assert.Contains("art/SYNTHETIC_MODEL.BH3", collisions.Select(entry => entry.Path));

        var refused = Assert.Single(
            diagnostics.Entries,
            entry => entry.Reason == RonAnimationImporter.AssetUnresolvedReason);
        Assert.Equal(ExternalImportStatus.Failed, refused.Status);
        Assert.Equal(ModelPath, refused.Path);
        Assert.Equal(UnitKey, refused.UnitKey);
        Assert.Equal(Slot, refused.Slot);
    }

    [Fact]
    public void ImportAnimation_MalformedUnitRow_ReturnsNullWithForwardedDiagnostic()
    {
        var fileSystem = CreateFixtureFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, UnitGraphicsXml.Replace("scale=\"1.15\"", "scale=\"oops\""));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonAnimationImporter(diagnostics);

        Assert.Null(importer.ImportAnimation(UnitKey + "#slot=" + Slot, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonUnitCatalog.InvalidXmlReason, entry.Reason);
        Assert.Equal(UnitGraphicsPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Null(entry.Slot);
    }

    [Fact]
    public void ImportSlot_NullOrEmptyArguments_Throw()
    {
        var fileSystem = CreateFixtureFileSystem();
        var importer = new RonAnimationImporter();
        var binding = ResolveBinding(fileSystem);
        var context = new AssetImportContext(fileSystem, null);

        Assert.Throws<ArgumentNullException>(() => importer.ImportSlot(null!, Slot, context));
        Assert.Throws<ArgumentNullException>(() => importer.ImportSlot(binding, null!, context));
        Assert.Throws<ArgumentException>(() => importer.ImportSlot(binding, string.Empty, context));
        Assert.Throws<ArgumentNullException>(() => importer.ImportSlot(binding, Slot, null!));
    }

    // ---- fixture helpers ---------------------------------------------------------------------

    private static MemoryFileSystem CreateFixtureFileSystem(bool includeModel = true)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(UnitGraphicsPath, UnitGraphicsXml);
        fileSystem.AddFile("Data/anim_graphics.xml", AnimGraphicsXml);
        if (includeModel)
        {
            fileSystem.AddFile(ModelPath, TwoBoneModel());
        }

        fileSystem.AddFile(TexturePath, new byte[] { 0x01 });
        fileSystem.AddFile(ClipPath, TwoTrackClip());
        return fileSystem;
    }

    private static RonUnitBinding ResolveBinding(MemoryFileSystem fileSystem)
    {
        var result = new RonUnitCatalog(fileSystem).ResolveUnit(UnitKey);
        Assert.NotNull(result.Binding);
        Assert.Empty(result.Diagnostics.Entries);
        return result.Binding!;
    }

    /// <summary>A fully resolved binding over the fixture paths with the 1.15 XML scale.</summary>
    private static RonUnitBinding Binding(params RonAnimSlotBinding[] animations)
    {
        return new RonUnitBinding(
            UnitKey,
            ModelPath,
            ResolvedModelPath: ModelPath,
            TexturePath,
            ResolvedTexturePath: TexturePath,
            1.15f,
            Skeleton: null,
            animations,
            BoundingVolumes: null,
            Events: []);
    }

    // ---- derived expectations ----------------------------------------------------------------

    private static Vector3 OffsetTranslation(ImportedAnimation animation, int bone, int keyIndex)
    {
        return new Vector3(
            Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes[keyIndex].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes[keyIndex].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes[keyIndex].FloatValue);
    }

    /// <summary>
    /// Runtime composition from the imported channels (offset) and the bound root, as the engine
    /// does: <c>AnimatedOffset.Matrix * bind.Matrix</c>.
    /// </summary>
    private static Matrix4x4 ComposeOffsetWithBind(
        ImportedAnimation animation, int bone, int keyIndex,
        Vector3 bindTranslation, Quaternion bindRotation, float bindScale)
    {
        var offsetRotation = Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes[keyIndex].QuaternionValue;
        var offset = new Transform(OffsetTranslation(animation, bone, keyIndex), offsetRotation, 1f).Matrix;
        var bind = new Transform(bindTranslation, bindRotation, bindScale).Matrix;
        return offset * bind;
    }

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        var e = Flatten(expected);
        var a = Flatten(actual);
        for (var i = 0; i < 16; i++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(e[i]));
            Assert.True(
                MathF.Abs(e[i] - a[i]) <= tolerance,
                $"Matrix element {i}: expected {e[i]} but was {a[i]}.");
        }
    }

    private static float[] Flatten(Matrix4x4 m) => new[]
    {
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44,
    };

    // ---- synthetic BHA framing ---------------------------------------------------------------

    private readonly record struct KeySpec(float Duration, Quaternion Rotation, Vector3 Translation);

    private const ushort BhaRootId = 0;
    private const ushort BhaTrackId = 8;
    private const ushort BhaKeysId = 7;

    private static byte[] Clip(params byte[][] rootChildren)
        => SyntheticBh3Builder.Chunk(BhaRootId, Array.Empty<byte>(), rootChildren);

    /// <summary>A track: its keys chunk first, then child track chunks in preorder.</summary>
    private static byte[] Track(byte[] keysChunk, params byte[][] childTracks)
    {
        var children = new byte[childTracks.Length + 1][];
        children[0] = keysChunk;
        Array.Copy(childTracks, 0, children, 1, childTracks.Length);
        return SyntheticBh3Builder.Chunk(BhaTrackId, Array.Empty<byte>(), children);
    }

    /// <summary>
    /// Two-track chain matching the two-bone model. <paramref name="rootExtraRecords"/> appends
    /// whole key records past the declared count, which the reader ignores and reports.
    /// </summary>
    private static byte[] TwoTrackClip(int rootExtraRecords = 0)
        => Clip(Track(KeysChunk(RootKeys, rootExtraRecords), Track(KeysChunk(ChildKeys, extraRecords: 0))));

    /// <summary>Three-track fan: the root carries two child tracks against the model's one.</summary>
    private static byte[] ThreeTrackClip(int rootExtraRecords = 0)
        => Clip(Track(
            KeysChunk(RootKeys, rootExtraRecords),
            Track(KeysChunk(ChildKeys, extraRecords: 0)),
            Track(KeysChunk(ChildKeys, extraRecords: 0))));

    private static byte[] KeysChunk(KeySpec[] keys, int extraRecords)
    {
        var parts = new byte[keys.Length + extraRecords + 1][];
        parts[0] = SyntheticBh3Builder.I32(keys.Length);
        for (var i = 0; i < keys.Length + extraRecords; i++)
        {
            parts[i + 1] = KeyRecord(keys[i % keys.Length]);
        }

        return SyntheticBh3Builder.Chunk(BhaKeysId, SyntheticBh3Builder.Concat(parts));
    }

    /// <summary>36 bytes: f32 time, quaternion x y z w, vec3 translation, f32 repeat of quaternion x.</summary>
    private static byte[] KeyRecord(KeySpec key)
    {
        return SyntheticBh3Builder.Concat(
            SyntheticBh3Builder.F32(key.Duration),
            SyntheticBh3Builder.F32(key.Rotation.X),
            SyntheticBh3Builder.F32(key.Rotation.Y),
            SyntheticBh3Builder.F32(key.Rotation.Z),
            SyntheticBh3Builder.F32(key.Rotation.W),
            SyntheticBh3Builder.F32(key.Translation.X),
            SyntheticBh3Builder.F32(key.Translation.Y),
            SyntheticBh3Builder.F32(key.Translation.Z),
            SyntheticBh3Builder.F32(key.Rotation.X));
    }

    // ---- synthetic BH3 framing ---------------------------------------------------------------

    /// <summary>Two-bone chain: a rotated, translated root with one rotated, translated child.</summary>
    private static byte[] TwoBoneModel()
    {
        return SyntheticBh3Builder.Model(
            Mesh(4),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("root", 0, 2, RootBindStored, RootBindTranslation),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("child", 2, 2, ChildBindStored, ChildBindTranslation))));
    }

    private static byte[] Mesh(int vertexCount)
    {
        var positions = new Vector4[vertexCount];
        var normals = new Vector3[vertexCount];
        var textureCoordinates = new Vector2[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            positions[i] = new Vector4(i + 0.5f, -i - 1.5f, 2f * i - 3f, 1f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - i * 0.125f);
        }

        return SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(positions),
            SyntheticBh3Builder.NormalsChunk(normals),
            SyntheticBh3Builder.UvChunk(textureCoordinates),
            SyntheticBh3Builder.IndexChunk(0, 1, 2, 0, 2, 1));
    }
}
