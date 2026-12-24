using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Install-free catalog tests over a synthetic DiskFileSystem install in a unique temp directory:
/// tiny unit_graphics.xml / anim_graphics.xml and placeholder art files, asserting binding
/// contents and classified diagnostics (unit, slot, path, status, stable reason) rather than
/// mere diagnostic presence.
/// </summary>
public sealed class RonUnitCatalogTests : IDisposable
{
    private const string BaselineUnitGraphics = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <UNITS>
            <UNIT name="U-HOPLITE" model=".\art\model.bh3" texture=".\art\texture.tga" scale="1.15" skeleton="Biped">
              <ANIM name="CHAR_DEFAULT" file="Hoplite Default"/>
              <ANIM name="CHAR_SLOG" file="Hoplite Walk"/>
              <ANIM name="CHAR_WALK" file="Hoplite Walk"/>
              <ANIM name="CHAR_ATTACK1" file="Hoplite Attack1"/>
              <BOUNDINGVOLUMES>
                <SPHERE x="0" y="0" z="30" rad="40"/>
                <BOX x="1.5" y="2.5" z="3.5" x_width="4.5" y_width="5.5" z_width="6.5"/>
              </BOUNDINGVOLUMES>
              <EXISTEVENT starttime="333" endtime="1220" anim="CHAR_ATTACK1" type="ArcherArrow" node="0"/>
              <SOUNDEVENT starttime="1232" anim="CHAR_ATTACK1" file="ATTACK"/>
            </UNIT>
            <UNIT name="U-SECOND" model=".\art\second.bh3" texture=".\art\texture.tga" scale="0.9">
              <ANIM name="CHAR_DEFAULT" file="Hoplite Default"/>
            </UNIT>
          </UNITS>
          <SKELETONS>
            <SKELETON name="Biped" texture=".\art\skeleton.tga" model=".\art\skeleton.bh3"/>
          </SKELETONS>
        </ROOT>
        """;

    private const string BaselineAnimGraphics = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ROOT>
          <ANIMATIONS>
            <LOOPING>
              <ANIM name="Hoplite Default" file=".\art\clips\clip_default.bha"/>
              <ANIM name="Hoplite Walk" file=".\art\clips\clip_walk.bha"/>
            </LOOPING>
            <NONLOOPING>
              <ANIM name="Hoplite Attack1" file=".\art\clips\clip_attack.bha"/>
            </NONLOOPING>
          </ANIMATIONS>
        </ROOT>
        """;

    private readonly string _root;

    public RonUnitCatalogTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "panopticon-ron-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        WriteBaselineInstall();
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Normalize_ConvertsSeparatorsAndStripsLeadingDotSlashWhilePreservingCasing()
    {
        Assert.Equal("art/hoplite.bh3", RonPathNormalizer.Normalize(".\\art\\hoplite.bh3"));
        Assert.Equal("art/Horse.BH3", RonPathNormalizer.Normalize("art/Horse.BH3"));
        Assert.Equal("Art/Sub/Clip.BHa", RonPathNormalizer.Normalize("./Art/Sub\\Clip.BHa"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Normalize_RejectsEmptyPathsAsEmpty(string path)
    {
        var exception = Assert.Throws<InvalidDataException>(() => RonPathNormalizer.Normalize(path));

        Assert.Contains("empty", exception.Message);
    }

    [Theory]
    [InlineData("/art/hoplite.bh3", "rooted")]
    [InlineData("\\art\\hoplite.bh3", "rooted")]
    [InlineData("C:/art/hoplite.bh3", "drive-qualified")]
    [InlineData("art/../hoplite.bh3", "'.' or '..'")]
    [InlineData("art/./hoplite.bh3", "'.' or '..'")]
    [InlineData(".", "'.' or '..'")]
    [InlineData("..", "'.' or '..'")]
    [InlineData("art//hoplite.bh3", "empty path segment")]
    [InlineData("art/", "empty path segment")]
    [InlineData(".\\", "names no file")]
    public void Normalize_RejectsUnsafePathsAndNamesThePath(string path, string expectedMessagePart)
    {
        var exception = Assert.Throws<InvalidDataException>(() => RonPathNormalizer.Normalize(path));

        Assert.Contains(expectedMessagePart, exception.Message);
        Assert.Contains(path, exception.Message);
    }

    [Fact]
    public void AssetIndex_ResolvesMixedCaseNestedPathsFromActualEntries()
    {
        var index = new RonAssetIndex(new DiskFileSystem(_root));

        var entries = index.Resolve("art/clips/clip_default.bha");
        var entry = Assert.Single(entries);
        Assert.Equal("Art/Clips/Clip_Default.BHa", RonPathNormalizer.Normalize(entry.FilePath));

        Assert.Single(index.Resolve("art/model.bh3"));
        Assert.Single(index.Resolve("Art/Skeleton.TGA"));
        Assert.Empty(index.Resolve("art/absent.bh3"));
    }

    [Fact]
    public void AssetIndex_UnrelatedInstallCollisionsDoNotPoisonTheCatalog()
    {
        Write("unused/dupe.Bha", "colliding placeholder");
        Write("unused/dupe.bha", "colliding placeholder");

        var catalog = CreateCatalog();

        var result = catalog.ResolveUnit("U-HOPLITE");
        Assert.Empty(result.Diagnostics.Entries);
        Assert.NotNull(result.Binding);

        var index = new RonAssetIndex(new DiskFileSystem(_root));
        Assert.Equal(2, index.Resolve("unused/dupe.bha").Count);
    }

    [Fact]
    public void Catalog_ExposesUnitKeysSkeletonsAndFullUnitBinding()
    {
        var catalog = CreateCatalog();

        Assert.Equal(new[] { "U-HOPLITE", "U-SECOND" }, catalog.UnitKeys);

        var skeleton = Assert.Single(catalog.Skeletons);
        Assert.Equal("Biped", skeleton.Name);
        Assert.Equal("art/skeleton.bh3", skeleton.ModelPath);
        Assert.Equal("art/skeleton.tga", skeleton.TexturePath);

        var result = catalog.ResolveUnit("U-HOPLITE");
        Assert.Empty(result.Diagnostics.Entries);

        var binding = result.Binding;
        Assert.NotNull(binding);
        Assert.Equal("U-HOPLITE", binding!.UnitKey);
        Assert.Equal("art/model.bh3", binding.ModelPath);
        Assert.Equal("Art/Model.BH3", binding.ResolvedModelPath);
        Assert.Equal("art/texture.tga", binding.TexturePath);
        Assert.Equal("Art/Texture.TGA", binding.ResolvedTexturePath);
        Assert.Equal(1.15f, binding.Scale);

        Assert.NotNull(binding.Skeleton);
        Assert.Equal("Biped", binding.Skeleton!.Name);
        Assert.Equal("art/skeleton.bh3", binding.Skeleton.ModelPath);
        Assert.Equal("art/skeleton.tga", binding.Skeleton.TexturePath);

        Assert.NotNull(binding.BoundingVolumes);
        var sphere = Assert.Single(binding.BoundingVolumes!.Spheres);
        Assert.Equal(0f, sphere.X);
        Assert.Equal(0f, sphere.Y);
        Assert.Equal(30f, sphere.Z);
        Assert.Equal(40f, sphere.Radius);

        var box = Assert.Single(binding.BoundingVolumes.Boxes);
        Assert.Equal(1.5f, box.X);
        Assert.Equal(2.5f, box.Y);
        Assert.Equal(3.5f, box.Z);
        Assert.Equal(4.5f, box.XWidth);
        Assert.Equal(5.5f, box.YWidth);
        Assert.Equal(6.5f, box.ZWidth);

        Assert.Equal(2, binding.Events.Count);
        var exist = binding.Events.Single(@event => @event.Kind == "EXISTEVENT");
        Assert.Equal(333f, exist.StartTime);
        Assert.Equal(1220f, exist.EndTime);
        Assert.Equal("ArcherArrow", exist.Attributes["type"]);
        Assert.Equal("CHAR_ATTACK1", exist.Attributes["anim"]);
        Assert.Equal("0", exist.Attributes["node"]);

        var sound = binding.Events.Single(@event => @event.Kind == "SOUNDEVENT");
        Assert.Equal(1232f, sound.StartTime);
        Assert.Null(sound.EndTime);
        Assert.Equal("ATTACK", sound.Attributes["file"]);

        Assert.Equal(4, binding.Animations.Count);
        var defaultSlot = Assert.Single(binding.Animations, animation => animation.Slot == "CHAR_DEFAULT");
        Assert.Equal("Hoplite Default", defaultSlot.SymbolicName);
        Assert.Equal("art/clips/clip_default.bha", defaultSlot.ClipPath);
        Assert.Equal("Art/Clips/Clip_Default.BHa", defaultSlot.ResolvedClipPath);

        var attackSlot = Assert.Single(binding.Animations, animation => animation.Slot == "CHAR_ATTACK1");
        Assert.Equal("art/clips/clip_attack.bha", attackSlot.ClipPath);
        Assert.Equal("Art/Clips/Clip_Attack.BHa", attackSlot.ResolvedClipPath);
    }

    [Fact]
    public void Catalog_IdenticalDuplicateAnimDefinitionsResolveOnce()
    {
        Write("Data/anim_graphics.xml", BaselineAnimGraphics.Replace(
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>",
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>" +
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>"));

        var catalog = CreateCatalog();

        var result = catalog.ResolveUnit("U-HOPLITE");

        Assert.Empty(result.Diagnostics.Entries);
        var slog = Assert.Single(result.Binding!.Animations, animation => animation.Slot == "CHAR_SLOG");
        var walk = Assert.Single(result.Binding.Animations, animation => animation.Slot == "CHAR_WALK");
        Assert.Equal("art/clips/clip_walk.bha", slog.ClipPath);
        Assert.Equal("Art/Clips/Clip_Walk.BHa", slog.ResolvedClipPath);
        Assert.Equal(slog.ClipPath, walk.ClipPath);
        Assert.Equal(slog.ResolvedClipPath, walk.ResolvedClipPath);
    }

    [Fact]
    public void Catalog_RetainsEveryBoundingVolumeChildInDocumentOrder()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace(
            "<BOX x=\"1.5\" y=\"2.5\" z=\"3.5\" x_width=\"4.5\" y_width=\"5.5\" z_width=\"6.5\"/>",
            "<BOX x=\"1.5\" y=\"2.5\" z=\"3.5\" x_width=\"4.5\" y_width=\"5.5\" z_width=\"6.5\"/>" +
            "<BOX x=\"7\" y=\"8\" z=\"9\" x_width=\"10\" y_width=\"11\" z_width=\"12\"/>"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        Assert.Empty(result.Diagnostics.Entries);
        var volumes = result.Binding!.BoundingVolumes;
        Assert.NotNull(volumes);
        Assert.Single(volumes!.Spheres);
        Assert.Equal(2, volumes.Boxes.Count);
        Assert.Equal(4.5f, volumes.Boxes[0].XWidth);
        Assert.Equal(6.5f, volumes.Boxes[0].ZWidth);
        Assert.Equal(7f, volumes.Boxes[1].X);
        Assert.Equal(8f, volumes.Boxes[1].Y);
        Assert.Equal(9f, volumes.Boxes[1].Z);
        Assert.Equal(10f, volumes.Boxes[1].XWidth);
        Assert.Equal(11f, volumes.Boxes[1].YWidth);
        Assert.Equal(12f, volumes.Boxes[1].ZWidth);
    }

    [Fact]
    public void Catalog_EmptyBoundingVolumesContainerRetainsPresence()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics
            .Replace("<SPHERE x=\"0\" y=\"0\" z=\"30\" rad=\"40\"/>" + Environment.NewLine + "        ", string.Empty)
            .Replace("<BOX x=\"1.5\" y=\"2.5\" z=\"3.5\" x_width=\"4.5\" y_width=\"5.5\" z_width=\"6.5\"/>" + Environment.NewLine + "      </BOUNDINGVOLUMES>", "</BOUNDINGVOLUMES>"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        Assert.Empty(result.Diagnostics.Entries);
        var volumes = result.Binding!.BoundingVolumes;
        Assert.NotNull(volumes);
        Assert.Empty(volumes!.Spheres);
        Assert.Empty(volumes.Boxes);
    }

    [Fact]
    public void Catalog_CaseDifferingDuplicateAnimRowsResolveWithoutAmbiguity()
    {
        Write("Data/anim_graphics.xml", BaselineAnimGraphics.Replace(
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>",
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>" +
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\CLIP_WALK.BHA\"/>"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        Assert.Empty(result.Diagnostics.Entries);
        var slog = Assert.Single(result.Binding!.Animations, animation => animation.Slot == "CHAR_SLOG");
        var walk = Assert.Single(result.Binding.Animations, animation => animation.Slot == "CHAR_WALK");
        Assert.Equal("art/clips/clip_walk.bha", slog.ClipPath);
        Assert.Equal("Art/Clips/Clip_Walk.BHa", slog.ResolvedClipPath);
        Assert.Equal(slog.ClipPath, walk.ClipPath);
        Assert.Equal(slog.ResolvedClipPath, walk.ResolvedClipPath);
    }

    [Fact]
    public void MissingModel_FailsWithAssetMissingAndLeavesReferenceUnresolved()
    {
        File.Delete(Path.Combine(_root, "Art", "Model.BH3"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = SingleDiagnostic(result, RonUnitCatalog.AssetMissingReason);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Null(diagnostic.Slot);
        Assert.Equal("art/model.bh3", diagnostic.Path);

        Assert.NotNull(result.Binding);
        Assert.Null(result.Binding!.ResolvedModelPath);
        Assert.Equal("Art/Texture.TGA", result.Binding.ResolvedTexturePath);
    }

    [Fact]
    public void MissingTexture_ImportsWithDiagnosticsAndKeepsBindingAvailable()
    {
        File.Delete(Path.Combine(_root, "Art", "Texture.TGA"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = SingleDiagnostic(result, RonUnitCatalog.TextureMissingReason);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Status);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Null(diagnostic.Slot);
        Assert.Equal("art/texture.tga", diagnostic.Path);

        Assert.NotNull(result.Binding);
        Assert.Equal("Art/Model.BH3", result.Binding!.ResolvedModelPath);
        Assert.Null(result.Binding.ResolvedTexturePath);
        Assert.All(result.Binding.Animations, animation => Assert.NotNull(animation.ResolvedClipPath));
    }

    [Fact]
    public void MissingSkeleton_FailsWithSkeletonMissingAndSourceXmlPath()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace("skeleton=\"Biped\"", "skeleton=\"Ghost\""));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = SingleDiagnostic(result, RonUnitCatalog.SkeletonMissingReason);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Null(diagnostic.Slot);
        Assert.Equal(RonUnitCatalog.UnitGraphicsPath, diagnostic.Path);

        Assert.NotNull(result.Binding);
        Assert.Null(result.Binding!.Skeleton);
        Assert.Equal("Art/Model.BH3", result.Binding.ResolvedModelPath);
    }

    [Fact]
    public void MissingSymbolicAnimRow_FailsWithAnimationMissingAndKeepsOtherSlots()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace(
            "<ANIM name=\"CHAR_WALK\" file=\"Hoplite Walk\"/>",
            "<ANIM name=\"CHAR_WALK\" file=\"Hoplite Walk\"/>" +
            "<ANIM name=\"CHAR_EXTRA\" file=\"No Such Row\"/>"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = SingleDiagnostic(result, RonUnitCatalog.AnimationMissingReason);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Equal("CHAR_EXTRA", diagnostic.Slot);
        Assert.Equal(RonUnitCatalog.AnimGraphicsPath, diagnostic.Path);

        Assert.Equal(5, result.Binding!.Animations.Count);
        var extra = Assert.Single(result.Binding.Animations, animation => animation.Slot == "CHAR_EXTRA");
        Assert.Equal("No Such Row", extra.SymbolicName);
        Assert.Null(extra.ClipPath);
        Assert.Null(extra.ResolvedClipPath);
        Assert.All(
            result.Binding.Animations.Where(animation => animation.Slot != "CHAR_EXTRA"),
            animation => Assert.NotNull(animation.ResolvedClipPath));
    }

    [Fact]
    public void MissingClipFile_FailsWithAssetMissingAndKeepsTheSlot()
    {
        File.Delete(Path.Combine(_root, "Art", "Clips", "Clip_Walk.BHa"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostics = result.Diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.AssetMissingReason)
            .ToList();
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(diagnostics, entry => Assert.Equal("U-HOPLITE", entry.UnitKey));
        Assert.All(diagnostics, entry => Assert.Equal("art/clips/clip_walk.bha", entry.Path));
        Assert.Single(diagnostics, entry => entry.Slot == "CHAR_SLOG");
        Assert.Single(diagnostics, entry => entry.Slot == "CHAR_WALK");

        var slog = Assert.Single(result.Binding!.Animations, animation => animation.Slot == "CHAR_SLOG");
        Assert.Equal("art/clips/clip_walk.bha", slog.ClipPath);
        Assert.Null(slog.ResolvedClipPath);
        Assert.Equal(4, result.Binding.Animations.Count);
        var defaultSlot = Assert.Single(result.Binding.Animations, animation => animation.Slot == "CHAR_DEFAULT");
        Assert.Equal("Art/Clips/Clip_Default.BHa", defaultSlot.ResolvedClipPath);
    }

    [Fact]
    public void ConflictingDuplicateAnimRows_FailAsAmbiguousWithBothPaths()
    {
        Write("Data/anim_graphics.xml", BaselineAnimGraphics.Replace(
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>",
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_walk.bha\"/>" +
            "<ANIM name=\"Hoplite Walk\" file=\".\\art\\clips\\clip_run.bha\"/>"));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var ambiguous = result.Diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.AnimationAmbiguousReason)
            .ToList();
        Assert.Equal(4, ambiguous.Count);
        Assert.All(ambiguous, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(ambiguous, entry => Assert.Equal("U-HOPLITE", entry.UnitKey));
        Assert.Equal(2, ambiguous.Count(entry => entry.Slot == "CHAR_SLOG"));
        Assert.Equal(2, ambiguous.Count(entry => entry.Slot == "CHAR_WALK"));
        Assert.Contains("art/clips/clip_walk.bha", ambiguous.Select(entry => entry.Path));
        Assert.Contains("art/clips/clip_run.bha", ambiguous.Select(entry => entry.Path));

        var slog = Assert.Single(result.Binding!.Animations, animation => animation.Slot == "CHAR_SLOG");
        Assert.Null(slog.ClipPath);
        Assert.Null(slog.ResolvedClipPath);
        var defaultSlot = Assert.Single(result.Binding.Animations, animation => animation.Slot == "CHAR_DEFAULT");
        Assert.Equal("Art/Clips/Clip_Default.BHa", defaultSlot.ResolvedClipPath);
    }

    [Fact]
    public void FileCaseCollision_FailsWithBothActualPaths()
    {
        Write("art/model.bh3", "colliding model");

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var collisions = result.Diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.CaseCollisionReason)
            .ToList();
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(collisions, entry => Assert.Equal("U-HOPLITE", entry.UnitKey));
        Assert.All(collisions, entry => Assert.Null(entry.Slot));
        Assert.Contains("Art/Model.BH3", collisions.Select(entry => entry.Path));
        Assert.Contains("art/model.bh3", collisions.Select(entry => entry.Path));

        Assert.NotNull(result.Binding);
        Assert.Null(result.Binding!.ResolvedModelPath);
        Assert.Equal("Art/Texture.TGA", result.Binding.ResolvedTexturePath);
    }

    [Fact]
    public void DirectoryCaseCollision_FailsWithBothActualPaths()
    {
        Write("ART/Model.bh3", "colliding model");

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var collisions = result.Diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.CaseCollisionReason)
            .ToList();
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(collisions, entry => Assert.Equal("U-HOPLITE", entry.UnitKey));
        Assert.Contains("Art/Model.BH3", collisions.Select(entry => entry.Path));
        Assert.Contains("ART/Model.bh3", collisions.Select(entry => entry.Path));

        Assert.NotNull(result.Binding);
        Assert.Null(result.Binding!.ResolvedModelPath);
    }

    [Fact]
    public void MalformedUnitGraphics_FailsConstructionNamingThePath()
    {
        Write("Data/unit_graphics.xml", "<ROOT><UNITS><UNIT name=\"Broken\"");

        var exception = Assert.Throws<InvalidDataException>(() => CreateCatalog());

        Assert.Contains(RonUnitCatalog.UnitGraphicsPath, exception.Message);
    }

    [Fact]
    public void UnsafeAnimGraphicsPath_FailsConstructionNamingTheXmlPath()
    {
        Write("Data/anim_graphics.xml", BaselineAnimGraphics.Replace(
            ".\\art\\clips\\clip_walk.bha",
            "..\\art\\clips\\clip_walk.bha"));

        var exception = Assert.Throws<InvalidDataException>(() => CreateCatalog());

        Assert.Contains(RonUnitCatalog.AnimGraphicsPath, exception.Message);
        Assert.Contains("..\\art\\clips\\clip_walk.bha", exception.Message);
    }

    [Fact]
    public void InvalidScale_IsolatedFromValidSecondUnit()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace("scale=\"1.15\"", "scale=\"oops\""));

        var catalog = CreateCatalog();

        Assert.Equal(new[] { "U-HOPLITE", "U-SECOND" }, catalog.UnitKeys);

        var hoplite = catalog.ResolveUnit("U-HOPLITE");
        var diagnostic = Assert.Single(hoplite.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RonUnitCatalog.InvalidXmlReason, diagnostic.Reason);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Null(diagnostic.Slot);
        Assert.Equal(RonUnitCatalog.UnitGraphicsPath, diagnostic.Path);
        Assert.Null(hoplite.Binding);

        var second = catalog.ResolveUnit("U-SECOND");
        Assert.Empty(second.Diagnostics.Entries);
        Assert.NotNull(second.Binding);
        Assert.Equal(0.9f, second.Binding!.Scale);
        Assert.Equal("Art/Second.BH3", second.Binding.ResolvedModelPath);
        Assert.Null(second.Binding.Skeleton);
        Assert.Null(second.Binding.BoundingVolumes);
    }

    [Fact]
    public void MissingScale_IsInvalidXml()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace(" scale=\"1.15\"", string.Empty));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RonUnitCatalog.InvalidXmlReason, diagnostic.Reason);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Equal(RonUnitCatalog.UnitGraphicsPath, diagnostic.Path);
        Assert.Null(result.Binding);
    }

    [Fact]
    public void InvalidBoundsValue_IsInvalidXmlWithSourcePath()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics.Replace("rad=\"40\"", "rad=\"wide\""));

        var catalog = CreateCatalog();
        var result = catalog.ResolveUnit("U-HOPLITE");

        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RonUnitCatalog.InvalidXmlReason, diagnostic.Reason);
        Assert.Equal("U-HOPLITE", diagnostic.UnitKey);
        Assert.Equal(RonUnitCatalog.UnitGraphicsPath, diagnostic.Path);
        Assert.Null(result.Binding);

        var second = catalog.ResolveUnit("U-SECOND");
        Assert.NotNull(second.Binding);
    }

    [Fact]
    public void MissingUnitGraphics_FailsConstructionNamingThePath()
    {
        File.Delete(Path.Combine(_root, "Data", "unit_graphics.xml"));

        var exception = Assert.Throws<InvalidDataException>(() => CreateCatalog());

        Assert.Contains(RonUnitCatalog.UnitGraphicsPath, exception.Message);
    }

    [Fact]
    public void MissingAnimGraphics_FailsConstructionNamingThePath()
    {
        File.Delete(Path.Combine(_root, "Data", "anim_graphics.xml"));

        var exception = Assert.Throws<InvalidDataException>(() => CreateCatalog());

        Assert.Contains(RonUnitCatalog.AnimGraphicsPath, exception.Message);
    }

    [Fact]
    public void CollidingUnitGraphics_FailsConstructionNamingBothPaths()
    {
        Write("Data/UNIT_graphics.XML", BaselineUnitGraphics);

        var exception = Assert.Throws<InvalidDataException>(() => CreateCatalog());

        Assert.Contains("Data/unit_graphics.xml", exception.Message);
        Assert.Contains("Data/UNIT_graphics.XML", exception.Message);
    }

    [Fact]
    public void UnknownUnitKey_ThrowsNamedException()
    {
        var catalog = CreateCatalog();

        var exception = Assert.Throws<InvalidDataException>(() => catalog.ResolveUnit("NO-SUCH-UNIT"));

        Assert.Contains("NO-SUCH-UNIT", exception.Message);
        Assert.Contains(RonUnitCatalog.UnitGraphicsPath, exception.Message);
    }

    private void WriteBaselineInstall()
    {
        Write("Data/unit_graphics.xml", BaselineUnitGraphics);
        Write("Data/anim_graphics.xml", BaselineAnimGraphics);
        Write("Art/Model.BH3", "placeholder model");
        Write("Art/Second.BH3", "placeholder model");
        Write("Art/Texture.TGA", "placeholder texture");
        Write("Art/Skeleton.BH3", "placeholder skeleton model");
        Write("Art/Skeleton.TGA", "placeholder skeleton texture");
        Write("Art/Clips/Clip_Default.BHa", "placeholder clip");
        Write("Art/Clips/Clip_Walk.BHa", "placeholder clip");
        Write("Art/Clips/Clip_Attack.BHa", "placeholder clip");
    }

    private RonUnitCatalog CreateCatalog()
    {
        return new RonUnitCatalog(new DiskFileSystem(_root));
    }

    private void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private static ExternalImportDiagnostic SingleDiagnostic(RonUnitResolveResult result, string reason)
    {
        return Assert.Single(result.Diagnostics.Entries, entry => entry.Reason == reason);
    }
}
