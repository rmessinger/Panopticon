#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.IO;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free catalog tests over synthetic XML documents. Coverage: UNIT
/// resolution with the doubled-backslash model form, invariant scale parsing
/// (missing scale is 1), the texture path rule (directory-carrying names go
/// under art/units/, bare names under the model's directory), ignored
/// texture roles, case-insensitive keys, unknown units, missing materials,
/// unusable UNIT rows, every LOD level with its own model, material,
/// textures, skeleton name, and EXISTREF resources plus the SelectLod view
/// switch, weighted stance parsing with Exist attachments (non-Exist events
/// excluded), skeleton-name joins and missing-skeleton diagnosis, the
/// invalid_xml classification of duplicate or invalid LOD levels and
/// malformed weights, loops, and paths, and the text-XML-only rejection of
/// binary bxml content through a synthetic multiplayer_data archive and
/// through the GetFile-based FileSystem loader.
/// </summary>
public sealed class RiseOfLegendsUnitCatalogTests
{
    private const string GraphicsXml = """
        <ROOT>
          <UNIT type="ASSASSIN" scale="1.8">
            <MODEL file=".\\art\\units\\vinci\\assassin_LOD_0.BH3"/>
            <PATH>
              <MATERIAL name="assassin.fx" type="units"/>
            </PATH>
            <LOD level="1">
              <MODEL file=".\\art\\units\\vinci\\assassin_LOD_1.BH3"/>
              <PATH>
                <MATERIAL name="assassin_hi.fx" type="units"/>
              </PATH>
            </LOD>
          </UNIT>
          <UNIT type="JAGUARKNIGHT" scale="2.4">
            <MODEL file=".\\art\\units\\cuotl\\jaguarknight_LOD_0.BH3"/>
            <PATH>
              <MATERIAL name="jaguarknight.fx" type="units"/>
            </PATH>
          </UNIT>
          <UNIT type="NOSCALE">
            <MODEL file="vinci\\bare_model.BH3"/>
            <PATH>
              <MATERIAL name="bare.fx" type="units"/>
            </PATH>
          </UNIT>
          <UNIT type="BADROW">
            <PATH>
              <MATERIAL name="orphan.fx" type="units"/>
            </PATH>
          </UNIT>
        </ROOT>
        """;

    private const string MaterialsXml = """
        <ROOT>
          <MATERIAL material_name="assassin.fx" base_material_name="UnitDot3teamcolor.fx">
            <TEXTURE name="assassin_diffuse_512.tga" role="diffusemap" category="VINCI"/>
            <TEXTURE name="assassin_dot3_512.tga" role="normalmap" category="VINCI"/>
            <TEXTURE name="assassin_TC_512.tga" role="teamcolormap" category="VINCI"/>
            <TEXTURE name="assassin_gloss.tga" role="glossmap" category="VINCI"/>
          </MATERIAL>
          <MATERIAL material_name="jaguarknight.fx" base_material_name="cuotlpulsereflect.fx">
            <TEXTURE name=".\\cuotl\\jaguar_diffuse_256.tga" role="diffusemap" category="ART_UNITS"/>
            <TEXTURE name=".\\cuotl\\jaguar_dot3_256.tga" role="normalmap" category="ART_UNITS"/>
            <TEXTURE name=".\\cuotl\\jaguar_team_256.tga" role="teamcolormap" category="ART_UNITS"/>
          </MATERIAL>
          <MATERIAL material_name="bare.fx" base_material_name="dot3.fx">
            <TEXTURE name="bare_diffuse.tga" role="diffusemap" category="VINCI"/>
          </MATERIAL>
          <MATERIAL material_name="assassin_hi.fx" base_material_name="dot3.fx">
            <TEXTURE name="assassin_hi_diffuse.tga" role="diffusemap" category="VINCI"/>
          </MATERIAL>
        </ROOT>
        """;

    [Fact]
    public void ResolveUnit_NormalizesModelAndTexturesAndKeepsLodZero()
    {
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(GraphicsXml), XDocument.Parse(MaterialsXml));
        var result = catalog.ResolveUnit("assassin");

        Assert.Null(result.Diagnostics.Entries.FirstOrDefault());
        var binding = result.Binding!;
        // The requested key passes through as the binding identity.
        Assert.Equal("assassin", binding.UnitKey);
        Assert.Equal(1.8f, binding.Scale);
        Assert.Equal("assassin.fx", binding.MaterialName);

        // The LOD 0 MODEL child is the binding; the LOD 1 element is ignored.
        Assert.Equal("art/units/vinci/assassin_LOD_0.BH3", binding.ModelPath);
        Assert.Equal(
        [
            new RiseOfLegendsUnitTexture("diffusemap", "art/units/vinci/assassin_diffuse_512.tga"),
            new RiseOfLegendsUnitTexture("normalmap", "art/units/vinci/assassin_dot3_512.tga"),
            new RiseOfLegendsUnitTexture("teamcolormap", "art/units/vinci/assassin_TC_512.tga"),
        ], binding.Textures);

        Assert.Equal(4, catalog.UnitKeys.Count);
        Assert.Equal(["ASSASSIN", "JAGUARKNIGHT", "NOSCALE", "BADROW"], catalog.UnitKeys);
    }

    [Fact]
    public void ResolveUnit_DirectoryCarryingTextureNamesGoUnderArtUnits()
    {
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(GraphicsXml), XDocument.Parse(MaterialsXml));
        var binding = catalog.ResolveUnit("JAGUARKNIGHT").Binding!;

        Assert.Equal(2.4f, binding.Scale);
        Assert.Equal("art/units/cuotl/jaguarknight_LOD_0.BH3", binding.ModelPath);
        Assert.Equal(
        [
            new RiseOfLegendsUnitTexture("diffusemap", "art/units/cuotl/jaguar_diffuse_256.tga"),
            new RiseOfLegendsUnitTexture("normalmap", "art/units/cuotl/jaguar_dot3_256.tga"),
            new RiseOfLegendsUnitTexture("teamcolormap", "art/units/cuotl/jaguar_team_256.tga"),
        ], binding.Textures);
    }

    [Fact]
    public void ResolveUnit_MissingScaleIsOne_AndBareTextureNamesUseTheModelDirectory()
    {
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(GraphicsXml), XDocument.Parse(MaterialsXml));
        var binding = catalog.ResolveUnit("noscale").Binding!;

        Assert.Equal(1f, binding.Scale);
        Assert.Equal("vinci/bare_model.BH3", binding.ModelPath);
        var texture = Assert.Single(binding.Textures);
        Assert.Equal(new RiseOfLegendsUnitTexture("diffusemap", "vinci/bare_diffuse.tga"), texture);
    }

    [Fact]
    public void ResolveUnit_UnknownUnitThrows()
    {
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(GraphicsXml), XDocument.Parse(MaterialsXml));

        var exception = Assert.Throws<InvalidDataException>(() => catalog.ResolveUnit("MISSING"));
        Assert.Contains("MISSING", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveUnit_MissingMaterialKeepsTheBindingWithoutTextures()
    {
        var graphics = XDocument.Parse("""
            <ROOT>
              <UNIT type="ORPHAN">
                <MODEL file="art\\units\\vinci\\orphan.BH3"/>
                <PATH>
                  <MATERIAL name="absent.fx" type="units"/>
                </PATH>
              </UNIT>
            </ROOT>
            """);
        var catalog = new RiseOfLegendsUnitCatalog(graphics, XDocument.Parse(MaterialsXml));
        var result = catalog.ResolveUnit("ORPHAN");

        var binding = result.Binding!;
        Assert.Equal("absent.fx", binding.MaterialName);
        Assert.Empty(binding.Textures);
        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Status);
        Assert.Equal(RiseOfLegendsUnitCatalog.MaterialMissingReason, diagnostic.Reason);
        Assert.Equal("absent.fx", diagnostic.Slot);
    }

    [Fact]
    public void ResolveUnit_UnusableRowFailsClassifiedWithoutBinding()
    {
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(GraphicsXml), XDocument.Parse(MaterialsXml));
        var result = catalog.ResolveUnit("BADROW");

        Assert.Null(result.Binding);
        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RiseOfLegendsUnitCatalog.InvalidXmlReason, diagnostic.Reason);
    }

    [Fact]
    public void LoadFromInstall_RejectsBinaryXmlWithTextOnlyMessage()
    {
        using var temp = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var bigsDirectory = Path.Combine(temp.Path, "BIGS");
        Directory.CreateDirectory(bigsDirectory);
        var fixture = SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("data/unit_graphics.xml", [0x62, 0x78, 0x6d, 0x6c, 0x01, 0x02]),
            new SyntheticWarBuilderBigBuilder.Entry("data/unit_materials.xml", "<ROOT/>"u8.ToArray()));
        File.WriteAllBytes(Path.Combine(bigsDirectory, "multiplayer_data.big"), fixture.Bytes);

        var exception = Assert.Throws<InvalidDataException>(() => RiseOfLegendsUnitCatalog.LoadFromInstall(temp.Path));
        Assert.Contains("not text XML", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bxml", exception.Message, StringComparison.Ordinal);
    }

    private const string LodGraphicsXml = """
        <ROOT>
          <UNIT type="ASSASSIN" scale="1.8">
            <MODEL file=".\\art\\units\\vinci\\assassin_LOD_0.BH3"/>
            <SKELETON name="Assassin" type="units">
              <EXISTREF type="Ammo" name="musket" ref_name="Imp_Musk_Musket_LOD_0"/>
              <EXISTREF type="Ammo" name="bullet" ref_name="Musket_ball"/>
            </SKELETON>
            <PATH>
              <MATERIAL name="assassin.fx" type="units"/>
            </PATH>
            <LOD level="1">
              <MODEL file=".\\art\\units\\vinci\\assassin_LOD_1.BH3"/>
              <SKELETON name="Assassin" type="units">
                <EXISTREF type="Ammo" name="musket" ref_name="Imp_Musk_Musket_LOD_0"/>
              </SKELETON>
              <PATH>
                <MATERIAL name="assassin_hi.fx" type="units"/>
              </PATH>
            </LOD>
            <LOD level="2">
              <MODEL file=".\\art\\units\\vinci\\assassin_LOD_2.BH3"/>
              <SKELETON name="Assassin" type="units">
                <EXISTREF type="Ammo" name="musket" ref_name="Imp_Musk_Musket_LOD_0"/>
              </SKELETON>
              <PATH>
                <MATERIAL name="assassin.fx" type="units"/>
              </PATH>
            </LOD>
          </UNIT>
          <UNIT type="JAGUARKNIGHT" scale="2.4">
            <MODEL file=".\\art\\units\\cuotl\\jaguarknight_LOD_0.BH3"/>
            <SKELETON name="JaguarKnight" type="units">
              <EXISTREF type="Ammo" name="summon" ref_name="drop_pod_med"/>
            </SKELETON>
            <PATH>
              <MATERIAL name="jaguarknight.fx" type="units"/>
            </PATH>
          </UNIT>
          <UNIT type="ABSENTSKELETON">
            <MODEL file="cuotl\\absent.BH3"/>
            <SKELETON name="Absent" type="units"/>
            <PATH>
              <MATERIAL name="jaguarknight.fx" type="units"/>
            </PATH>
          </UNIT>
          <UNIT type="DUPLICATELOD">
            <MODEL file="vinci\\dupe.BH3"/>
            <LOD level="1">
              <MODEL file="vinci\\dupe_1.BH3"/>
            </LOD>
            <LOD level="1">
              <MODEL file="vinci\\dupe_1b.BH3"/>
            </LOD>
          </UNIT>
          <UNIT type="LEVELLESSLOD">
            <MODEL file="vinci\\levelless.BH3"/>
            <LOD>
              <MODEL file="vinci\\levelless_1.BH3"/>
            </LOD>
          </UNIT>
          <UNIT type="ROOTEDLOD">
            <MODEL file="vinci\\rooted.BH3"/>
            <LOD level="1">
              <MODEL file="\\vinci\\rooted_1.BH3"/>
            </LOD>
          </UNIT>
        </ROOT>
        """;

    private const string LodMaterialsXml = """
        <ROOT>
          <MATERIAL material_name="assassin.fx">
            <TEXTURE name="assassin_diffuse.tga" role="diffusemap"/>
            <TEXTURE name="assassin_dot3.tga" role="normalmap"/>
          </MATERIAL>
          <MATERIAL material_name="assassin_hi.fx">
            <TEXTURE name="assassin_hi_diffuse.tga" role="diffusemap"/>
          </MATERIAL>
          <MATERIAL material_name="jaguarknight.fx">
            <TEXTURE name=".\\cuotl\\jaguar_diffuse.tga" role="diffusemap"/>
          </MATERIAL>
        </ROOT>
        """;

    private const string SkeletonsXml = """
        <ROOT>
          <SKELETON name="Assassin" type="Unit">
            <STANCEANIM anim="Idle">
              <ANIM file=".\\art\\units\\vinci\\idle_1.bha" weight="8">
                <EVENT event_type="Exist" start="0" end="5000" node="grip0 $$$" ref="musket"/>
                <EVENT event_type="EyeCandy" type="assassin_candy" start="800" end="1600" node="root $$$"/>
              </ANIM>
              <ANIM file=".\\art\\units\\vinci\\idle_2.bha" weight="1">
                <EVENT event_type="Exist" start="0" end="5000" node="grip0 $$$" ref="musket"/>
              </ANIM>
              <ANIM file=".\\art\\units\\vinci\\idle_3.bha" weight="1">
                <EVENT event_type="Exist" start="0" end="5000" node="grip0 $$$" ref="musket"/>
              </ANIM>
            </STANCEANIM>
            <STANCEANIM anim="Walk">
              <ANIM file=".\\art\\units\\vinci\\walk_1.bha">
                <GAMEEVENT event_type="Melee" time="416"/>
                <EVENT event_type="Exist" start="0" end="5000" node="grip0 $$$" ref="musket"/>
              </ANIM>
              <ANIM file=".\\art\\units\\vinci\\walk_2.bha">
                <EVENT event_type="DynamicExist" start="0" end="5000" node="grip0 $$$" ref="musket"/>
              </ANIM>
            </STANCEANIM>
            <STANCEANIM anim="Shot">
              <ANIM file=".\\art\\units\\vinci\\shot_1.BHa">
                <EVENT event_type="Exist" start="0" end="2643" node="grip1 $$$" ref="musket"/>
                <EVENT event_type="Exist" start="2643" end="5000" node="free1 $$$" ref="musket"/>
              </ANIM>
            </STANCEANIM>
            <STANCEANIM anim="Empty"/>
          </SKELETON>
          <SKELETON name="JaguarKnight" type="Unit">
            <STANCEANIM anim="Idle">
              <ANIM file=".\\art\\units\\cuotl\\jaguar_default.bha"/>
              <ANIM file=".\\art\\units\\cuotl\\jaguar_idle1.bha"/>
              <ANIM file=".\\art\\units\\cuotl\\jaguar_idle3.bha"/>
            </STANCEANIM>
            <STANCEANIM anim="Walk">
              <ANIM file=".\\art\\units\\cuotl\\jaguar_walk.bha" loops="4"/>
            </STANCEANIM>
          </SKELETON>
        </ROOT>
        """;

    private static RiseOfLegendsUnitCatalog NewLodCatalog() =>
        new(XDocument.Parse(LodGraphicsXml), XDocument.Parse(LodMaterialsXml), XDocument.Parse(SkeletonsXml));

    [Fact]
    public void ResolveUnit_ParsesEveryLodIndependentlyAndSelectLodSwitchesTheView()
    {
        var binding = NewLodCatalog().ResolveUnit("assassin").Binding!;

        Assert.Equal("art/units/vinci/assassin_LOD_0.BH3", binding.ModelPath);
        Assert.Equal("assassin.fx", binding.MaterialName);
        Assert.Equal("Assassin", binding.SkeletonName);
        Assert.Equal(
        [
            new RiseOfLegendsUnitTexture("diffusemap", "art/units/vinci/assassin_diffuse.tga"),
            new RiseOfLegendsUnitTexture("normalmap", "art/units/vinci/assassin_dot3.tga"),
        ], binding.Textures);
        Assert.Equal([new RiseOfLegendsExistRef("Ammo", "musket", "Imp_Musk_Musket_LOD_0"), new RiseOfLegendsExistRef("Ammo", "bullet", "Musket_ball")], binding.ExistRefs);

        // Every LOD level keeps its own model, material, texture list, and
        // EXISTREF records; LOD 1's textures resolve under the LOD 1 model
        // directory, LOD 0's under the LOD 0 directory.
        Assert.Equal([0, 1, 2], binding.Lods.Select(lod => lod.Level).ToArray());
        var lodOne = binding.Lods.Single(lod => lod.Level == 1);
        Assert.Equal("art/units/vinci/assassin_LOD_1.BH3", lodOne.ModelPath);
        Assert.Equal("assassin_hi.fx", lodOne.MaterialName);
        Assert.Equal([new RiseOfLegendsUnitTexture("diffusemap", "art/units/vinci/assassin_hi_diffuse.tga")], lodOne.Textures);
        Assert.Equal([new RiseOfLegendsExistRef("Ammo", "musket", "Imp_Musk_Musket_LOD_0")], lodOne.ExistRefs);
        var lodTwo = binding.Lods.Single(lod => lod.Level == 2);
        Assert.Equal("art/units/vinci/assassin_LOD_2.BH3", lodTwo.ModelPath);
        Assert.Equal("assassin.fx", lodTwo.MaterialName);

        // SelectLod switches exactly the viewed model, material, textures,
        // and EXISTREFs in one call and retains scale, skeleton, LODs, and
        // stances.
        var lodOneView = binding.SelectLod(1);
        Assert.Equal("assassin", lodOneView.UnitKey);
        Assert.Equal("art/units/vinci/assassin_LOD_1.BH3", lodOneView.ModelPath);
        Assert.Equal("assassin_hi.fx", lodOneView.MaterialName);
        Assert.Equal(lodOne.Textures, lodOneView.Textures);
        Assert.Equal(lodOne.ExistRefs, lodOneView.ExistRefs);
        Assert.Equal(binding.Scale, lodOneView.Scale);
        Assert.Equal(binding.SkeletonName, lodOneView.SkeletonName);
        Assert.Equal(binding.Lods, lodOneView.Lods);
        Assert.Equal(binding.Stances, lodOneView.Stances);
        Assert.Equal(3, lodOneView.Stances.Single(stance => stance.Name == "Idle").Choices.Count);

        var lodZeroView = binding.SelectLod(0);
        Assert.Equal(binding.ModelPath, lodZeroView.ModelPath);
        Assert.Equal(binding.MaterialName, lodZeroView.MaterialName);
        Assert.Equal(binding.Textures, lodZeroView.Textures);
        Assert.Equal(binding.ExistRefs, lodZeroView.ExistRefs);
    }

    [Fact]
    public void SelectLod_UnknownLevelThrowsNamingTheUnit()
    {
        var binding = NewLodCatalog().ResolveUnit("ASSASSIN").Binding!;

        var exception = Assert.Throws<InvalidDataException>(() => binding.SelectLod(9));
        Assert.Contains("ASSASSIN", exception.Message, StringComparison.Ordinal);
        Assert.Contains("9", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveUnit_ParsesWeightedStancesDefaultWeightsLoopsAndExistAttachments()
    {
        var binding = NewLodCatalog().ResolveUnit("ASSASSIN").Binding!;

        Assert.Equal(["Idle", "Walk", "Shot", "Empty"], binding.Stances.Select(stance => stance.Name).ToArray());
        var idle = Assert.Single(binding.Stances, stance => stance.Name == "Idle");
        Assert.Equal(
        [
            ("art/units/vinci/idle_1.bha", 8.0, 1),
            ("art/units/vinci/idle_2.bha", 1.0, 1),
            ("art/units/vinci/idle_3.bha", 1.0, 1),
        ], idle.Choices.Select(choice => (choice.AnimationPath, choice.Weight, choice.Loops)).ToArray());

        // The Exist event parses as an attachment record; the EyeCandy EVENT
        // on the same ANIM stays deferred and never becomes one.
        var idleOne = idle.Choices[0];
        Assert.Equal([new RiseOfLegendsExistAttachment("grip0 $$$", "musket", 0, 5000)], idleOne.Attachments);

        // The GAMEEVENT on walk_1 and the DynamicExist EVENT on walk_2 stay
        // deferred; default weights are 1.
        var walk = Assert.Single(binding.Stances, stance => stance.Name == "Walk");
        Assert.Equal(
        [
            ("art/units/vinci/walk_1.bha", 1.0, [new RiseOfLegendsExistAttachment("grip0 $$$", "musket", 0, 5000)]),
            ("art/units/vinci/walk_2.bha", 1.0, []),
        ], walk.Choices.Select(choice => (choice.AnimationPath, choice.Weight, choice.Attachments)).ToArray());

        // The Shot path keeps its XML case; both Exist events parse with
        // their own node and window.
        var shot = Assert.Single(binding.Stances, stance => stance.Name == "Shot");
        var shotChoice = Assert.Single(shot.Choices);
        Assert.Equal("art/units/vinci/shot_1.BHa", shotChoice.AnimationPath);
        Assert.Equal(
            [new RiseOfLegendsExistAttachment("grip1 $$$", "musket", 0, 2643), new RiseOfLegendsExistAttachment("free1 $$$", "musket", 2643, 5000)],
            shotChoice.Attachments);
        Assert.Empty(Assert.Single(binding.Stances, stance => stance.Name == "Empty").Choices);
    }

    [Fact]
    public void ResolveUnit_ParsesExplicitLoopsAndMultipleDefaultWeightClips()
    {
        var binding = NewLodCatalog().ResolveUnit("JAGUARKNIGHT").Binding!;

        Assert.Equal("JaguarKnight", binding.SkeletonName);
        Assert.Equal([new RiseOfLegendsExistRef("Ammo", "summon", "drop_pod_med")], binding.ExistRefs);
        var idle = Assert.Single(binding.Stances, stance => stance.Name == "Idle");
        Assert.Equal(
            ["art/units/cuotl/jaguar_default.bha", "art/units/cuotl/jaguar_idle1.bha", "art/units/cuotl/jaguar_idle3.bha"],
            idle.Choices.Select(choice => choice.AnimationPath).ToArray());
        Assert.All(idle.Choices, choice => Assert.Equal((1.0, 1), (choice.Weight, choice.Loops)));
        var walkChoice = Assert.Single(Assert.Single(binding.Stances, stance => stance.Name == "Walk").Choices);
        Assert.Equal((4, "art/units/cuotl/jaguar_walk.bha"), (walkChoice.Loops, walkChoice.AnimationPath));
    }

    [Fact]
    public void ResolveUnit_MissingSkeletonRowIsDiagnosedWithEmptyStances()
    {
        var result = NewLodCatalog().ResolveUnit("ABSENTSKELETON");

        var binding = result.Binding!;
        Assert.Equal("Absent", binding.SkeletonName);
        Assert.Empty(binding.Stances);
        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Status);
        Assert.Equal(RiseOfLegendsUnitCatalog.SkeletonMissingReason, diagnostic.Reason);
        Assert.Equal(RiseOfLegendsUnitCatalog.UnitSkeletonsPath, diagnostic.Path);
        Assert.Equal("Absent", diagnostic.Slot);
    }

    [Fact]
    public void ResolveUnit_TwoDocumentConstructorKeepsOldBehaviorWithoutStanceJoining()
    {
        // Without a skeletons document the join cannot be evaluated: no
        // diagnostics, empty stances, skeleton name retained.
        var catalog = new RiseOfLegendsUnitCatalog(XDocument.Parse(LodGraphicsXml), XDocument.Parse(LodMaterialsXml));
        var result = catalog.ResolveUnit("ASSASSIN");

        Assert.Null(result.Diagnostics.Entries.FirstOrDefault());
        var binding = result.Binding!;
        Assert.Equal("Assassin", binding.SkeletonName);
        Assert.Empty(binding.Stances);
        Assert.Equal(3, binding.Lods.Count);
        Assert.Equal(2, binding.ExistRefs.Count);
    }

    [Fact]
    public void ResolveUnit_DuplicateLodLevelClassifiesAsInvalidXml()
    {
        AssertInvalidXml(NewLodCatalog(), "DUPLICATELOD");
    }

    [Fact]
    public void ResolveUnit_LodWithoutLevelClassifiesAsInvalidXml()
    {
        AssertInvalidXml(NewLodCatalog(), "LEVELLESSLOD");
    }

    [Fact]
    public void ResolveUnit_RootedLodModelPathClassifiesAsInvalidXml()
    {
        AssertInvalidXml(NewLodCatalog(), "ROOTEDLOD");
    }

    [Theory]
    [InlineData("weight=\"-1\"")]
    [InlineData("weight=\"NaN\"")]
    [InlineData("weight=\"Infinity\"")]
    [InlineData("loops=\"0\"")]
    [InlineData("loops=\"-3\"")]
    [InlineData("file=\"\\art\\rooted.bha\"")]
    [InlineData("file=\"..\\art\\escape.bha\"")]
    public void ResolveUnit_MalformedStanceDataClassifiesAsInvalidXml(string animAttributes)
    {
        var graphics = XDocument.Parse("""
            <ROOT>
              <UNIT type="SCOUT">
                <MODEL file="vinci\\scout.BH3"/>
                <SKELETON name="Scout" type="units"/>
              </UNIT>
            </ROOT>
            """);
        var skeletons = XDocument.Parse($$"""
            <ROOT>
              <SKELETON name="Scout" type="Unit">
                <STANCEANIM anim="Idle">
                  <ANIM {{animAttributes}}/>
                </STANCEANIM>
              </SKELETON>
            </ROOT>
            """);
        var catalog = new RiseOfLegendsUnitCatalog(graphics, XDocument.Parse("<ROOT/>"), skeletons);

        AssertInvalidXml(catalog, "SCOUT");
    }

    [Fact]
    public void LoadFromInstall_RejectsBinarySkeletonXmlAsTextOnly()
    {
        using var temp = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var bigsDirectory = Path.Combine(temp.Path, "BIGS");
        Directory.CreateDirectory(bigsDirectory);
        var fixture = SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("data/unit_graphics.xml", "<ROOT/>"u8.ToArray()),
            new SyntheticWarBuilderBigBuilder.Entry("data/unit_materials.xml", "<ROOT/>"u8.ToArray()),
            new SyntheticWarBuilderBigBuilder.Entry("data/unit_skeletons.xml", [0x62, 0x78, 0x6d, 0x6c, 0x01, 0x02]));
        File.WriteAllBytes(Path.Combine(bigsDirectory, "multiplayer_data.big"), fixture.Bytes);

        var exception = Assert.Throws<InvalidDataException>(() => RiseOfLegendsUnitCatalog.LoadFromInstall(temp.Path));
        Assert.Contains("data/unit_skeletons.xml", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not text XML", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bxml", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromFileSystem_ReadsTheThreeTextEntriesWithoutAnInstallRoot()
    {
        using var temp = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var dataDirectory = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_graphics.xml"), FileSystemGraphicsXml);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_materials.xml"), FileSystemMaterialsXml);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_skeletons.xml"), FileSystemSkeletonsXml);

        var catalog = RiseOfLegendsUnitCatalog.LoadFromFileSystem(new DiskFileSystem(temp.Path));
        var result = catalog.ResolveUnit("scout");

        Assert.Null(result.Diagnostics.Entries.FirstOrDefault());
        var binding = result.Binding!;
        Assert.Equal("vinci/scout.BH3", binding.ModelPath);
        Assert.Equal([new RiseOfLegendsUnitTexture("diffusemap", "vinci/scout_diffuse.tga")], binding.Textures);
        Assert.Equal("Scout", binding.SkeletonName);
        var idleChoice = Assert.Single(Assert.Single(binding.Stances).Choices);
        Assert.Equal("vinci/scout_idle.bha", idleChoice.AnimationPath);
    }

    [Fact]
    public void LoadFromFileSystem_MissingEntryThrowsNamingThePath()
    {
        using var temp = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var dataDirectory = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_graphics.xml"), FileSystemGraphicsXml);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_materials.xml"), FileSystemMaterialsXml);

        var exception = Assert.Throws<InvalidDataException>(() => RiseOfLegendsUnitCatalog.LoadFromFileSystem(new DiskFileSystem(temp.Path)));
        Assert.Contains("data/unit_skeletons.xml", exception.Message, StringComparison.Ordinal);
        Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFromFileSystem_RejectsBinaryBxmlContent()
    {
        using var temp = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var dataDirectory = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllBytes(Path.Combine(dataDirectory, "unit_graphics.xml"), [0x62, 0x78, 0x6d, 0x6c, 0x01, 0x02]);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_materials.xml"), FileSystemMaterialsXml);
        File.WriteAllText(Path.Combine(dataDirectory, "unit_skeletons.xml"), FileSystemSkeletonsXml);

        var exception = Assert.Throws<InvalidDataException>(() => RiseOfLegendsUnitCatalog.LoadFromFileSystem(new DiskFileSystem(temp.Path)));
        Assert.Contains("not text XML", exception.Message, StringComparison.Ordinal);
        Assert.Contains("bxml", exception.Message, StringComparison.Ordinal);
    }

    private const string FileSystemGraphicsXml = """
        <ROOT>
          <UNIT type="SCOUT">
            <MODEL file="vinci\\scout.BH3"/>
            <SKELETON name="Scout" type="units"/>
            <PATH>
              <MATERIAL name="scout.fx" type="units"/>
            </PATH>
          </UNIT>
        </ROOT>
        """;

    private const string FileSystemMaterialsXml = """
        <ROOT>
          <MATERIAL material_name="scout.fx">
            <TEXTURE name="scout_diffuse.tga" role="diffusemap"/>
          </MATERIAL>
        </ROOT>
        """;

    private const string FileSystemSkeletonsXml = """
        <ROOT>
          <SKELETON name="Scout" type="Unit">
            <STANCEANIM anim="Idle">
              <ANIM file="vinci\\scout_idle.bha"/>
            </STANCEANIM>
          </SKELETON>
        </ROOT>
        """;

    private static void AssertInvalidXml(RiseOfLegendsUnitCatalog catalog, string unitKey)
    {
        var result = catalog.ResolveUnit(unitKey);
        Assert.Null(result.Binding);
        var diagnostic = Assert.Single(result.Diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RiseOfLegendsUnitCatalog.InvalidXmlReason, diagnostic.Reason);
    }
}
