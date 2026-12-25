#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free catalog tests over synthetic XML documents. Coverage: UNIT
/// resolution with the doubled-backslash model form, invariant scale parsing
/// (missing scale is 1), the texture path rule (directory-carrying names go
/// under art/units/, bare names under the model's directory), ignored
/// texture roles, case-insensitive keys, unknown units, missing materials,
/// unusable UNIT rows, and the text-XML-only rejection of binary bxml content
/// through a synthetic multiplayer_data archive.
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
}
