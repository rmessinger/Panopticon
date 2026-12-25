#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free ammo catalog tests over synthetic XML documents. Coverage:
/// ref_name resolution through ammo.xml to the normalized model path and the
/// Simple0 texture bound as the diffuse map (art-prefixed as shipped and bare
/// under the model's directory), the MATERIAL-path variant resolving through
/// unit_materials.xml with the unit texture path rule, case-insensitive keys
/// with first-row precedence, the missing-row diagnostic with no substitute,
/// and the resolve-time material_missing gap for a MATERIAL-path row without
/// a unit_materials entry. Expected paths are hand-written literals.
/// </summary>
public sealed class RiseOfLegendsAmmoCatalogTests
{
    private const string AmmoXml = """
        <ROOT>
          <!--Sound Categories-->
          <AMMO name="Imp_Musk_Musket_LOD_0" static_mesh="1">
            <MODEL file=".\\art\\units\\Vinci\\Imp_Musk_musket_LOD_0.BH3" />
            <TEXTURE file=".\\art\\units\\Vinci\\Imp_Musk_musket_diffuse_128.tga" role="Simple0" />
            <MAP name="Hierarchy with Normal Map" />
            <PATH>
              <RS name="Default" />
              <TEX role="Simple0" />
            </PATH>
          </AMMO>
          <AMMO name="Imp_Musk_Musket_LOD_0" static_mesh="1">
            <MODEL file=".\\art\\units\\duplicate_row.BH3" />
          </AMMO>
          <AMMO name="Synth_Material_Gun" static_mesh="1">
            <MODEL file=".\\art\\units\\synth\\Synth_gun.BH3" />
            <PATH>
              <MATERIAL name="synth_gun.fx" type="units" />
            </PATH>
          </AMMO>
          <AMMO name="Synth_Bare" static_mesh="1">
            <MODEL file="Synth_bare.BH3" />
            <TEXTURE file="synth_bare_diffuse.tga" role="Simple0" />
          </AMMO>
          <AMMO name="Synth_Unnamed_Material" static_mesh="1">
            <MODEL file=".\\art\\units\\synth\\Synth_material_missing.BH3" />
            <PATH>
              <MATERIAL name="absent.fx" type="units" />
            </PATH>
          </AMMO>
        </ROOT>
        """;

    private const string MaterialsXml = """
        <ROOT>
          <MATERIAL material_name="synth_gun.fx" base_material_name="dot3.fx">
            <TEXTURE name="synth_gun_diffuse_128.tga" role="diffusemap" category="VINCI" />
            <TEXTURE name="synth_gun_dot3_128.tga" role="normalmap" category="VINCI" />
            <TEXTURE name="synth_gloss.tga" role="glossmap" category="VINCI" />
          </MATERIAL>
        </ROOT>
        """;

    [Fact]
    public void RefName_ResolvesToModelPathAndSimple0DiffuseTexture()
    {
        var catalog = Catalog();

        var ammo = catalog.TryResolve("imp_musk_musket_lod_0");

        Assert.NotNull(ammo);
        Assert.Equal("Imp_Musk_Musket_LOD_0", ammo!.Name);
        Assert.Equal("art/units/Vinci/Imp_Musk_musket_LOD_0.BH3", ammo.ModelPath);
        var texture = Assert.Single(ammo.Textures);
        Assert.Equal("diffusemap", texture.Role);
        Assert.Equal("art/units/Vinci/Imp_Musk_musket_diffuse_128.tga", texture.Path);
    }

    [Fact]
    public void RefName_MatchesCaseInsensitively_AndDuplicateRowsKeepTheFirst()
    {
        var catalog = Catalog();

        Assert.Equal(["Imp_Musk_Musket_LOD_0", "Synth_Material_Gun", "Synth_Bare", "Synth_Unnamed_Material"], catalog.AmmoNames);
        Assert.Equal("art/units/Vinci/Imp_Musk_musket_LOD_0.BH3", catalog.TryResolve("IMP_MUSK_MUSKET_LOD_0")!.ModelPath);
    }

    [Fact]
    public void MaterialPathVariant_ResolvesTexturesThroughUnitMaterials()
    {
        var catalog = Catalog();

        var ammo = catalog.TryResolve("Synth_Material_Gun");

        Assert.NotNull(ammo);
        Assert.Equal("art/units/synth/Synth_gun.BH3", ammo!.ModelPath);
        // Bare material names resolve under the model's directory like UNIT rows; the glossmap
        // role is not kept.
        Assert.Equal(
        [
            new RiseOfLegendsUnitTexture("diffusemap", "art/units/synth/synth_gun_diffuse_128.tga"),
            new RiseOfLegendsUnitTexture("normalmap", "art/units/synth/synth_gun_dot3_128.tga"),
        ], ammo.Textures);
    }

    [Fact]
    public void BareTextureName_ResolvesUnderTheModelDirectory()
    {
        var catalog = Catalog();

        var ammo = catalog.TryResolve("Synth_Bare");

        Assert.NotNull(ammo);
        Assert.Equal("Synth_bare.BH3", ammo!.ModelPath);
        var texture = Assert.Single(ammo.Textures);
        Assert.Equal("art/units/synth_bare_diffuse.tga", texture.Path);
    }

    [Fact]
    public void UnknownRefName_DiagnosesAmmoRowMissing_AndReturnsNoSubstitute()
    {
        var catalog = Catalog();
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(catalog.TryResolve("absent_gun", diagnostics, "SYNTH"));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAmmoCatalog.AmmoRowMissingReason, entry.Reason);
        Assert.Equal(RiseOfLegendsAmmoCatalog.AmmoPath, entry.Path);
        Assert.Equal("SYNTH", entry.UnitKey);
        Assert.Equal("absent_gun", entry.Slot);
    }

    [Fact]
    public void MaterialPathVariantWithoutMaterialRow_DiagnosesMaterialMissing_AndResolvesUntextured()
    {
        var catalog = Catalog();
        var diagnostics = new ExternalImportDiagnostics();

        var ammo = catalog.TryResolve("Synth_Unnamed_Material", diagnostics);

        Assert.NotNull(ammo);
        Assert.Empty(ammo!.Textures);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAmmoCatalog.MaterialMissingReason, entry.Reason);
        Assert.Equal(RiseOfLegendsUnitCatalog.UnitMaterialsPath, entry.Path);
        Assert.Equal("absent.fx", entry.Slot);
    }

    [Fact]
    public void LoadFromFileSystem_ServesTheSameStrictTextParser()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(RiseOfLegendsAmmoCatalog.AmmoPath, AmmoXml);
        fileSystem.AddFile(RiseOfLegendsUnitCatalog.UnitMaterialsPath, MaterialsXml);

        var catalog = RiseOfLegendsAmmoCatalog.LoadFromFileSystem(fileSystem);

        Assert.Equal("art/units/Vinci/Imp_Musk_musket_LOD_0.BH3", catalog.TryResolve("Imp_Musk_Musket_LOD_0")!.ModelPath);
    }

    [Fact]
    public void BinaryAmmoXml_IsRejectedWithoutDecoding()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(RiseOfLegendsAmmoCatalog.AmmoPath, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        fileSystem.AddFile(RiseOfLegendsUnitCatalog.UnitMaterialsPath, MaterialsXml);

        Assert.Throws<InvalidDataException>(() => RiseOfLegendsAmmoCatalog.LoadFromFileSystem(fileSystem));
    }

    private static RiseOfLegendsAmmoCatalog Catalog()
        => new(XDocument.Parse(AmmoXml), XDocument.Parse(MaterialsXml));
}
