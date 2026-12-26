#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsWsModelMaterialTests
{
    [Fact]
    public void ReadsWsmodelAndNormalizesPaths()
    {
        const string xml = """
            <model version="1">
              <geometry>VariantMeshes\x.rigid_model_v2</geometry>
              <materials>
                <material part_index="2" lod_index="1">a\b.xml.material</material>
              </materials>
            </model>
            """;
        ThreeKingdomsWsModelFile file = ReadWsmodel(xml);
        Assert.Equal("VariantMeshes/x.rigid_model_v2", file.GeometryPath);
        Assert.Equal(new ThreeKingdomsWsModelMaterial(2, 1, "a/b.xml.material"), file.Materials[0]);
    }

    [Fact]
    public void ReadsWsmodelWithUtf8Bom()
    {
        const string xml = "<model><geometry>x.rigid_model_v2</geometry></model>";
        byte[] content = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(xml)).ToArray();
        ThreeKingdomsWsModelFile file = ThreeKingdomsWsModelFile.Read(new MemoryStream(content), "bom.wsmodel");
        Assert.Equal("x.rigid_model_v2", file.GeometryPath);
    }

    [Fact]
    public void ReadsMaterialAndKeepsFirstTextureSlot()
    {
        const string xml = """
            <material>
              <name>test</name>
              <shader>shaders/weighted.xml.shader</shader>
              <textures>
                <texture><slot version="2">base_colour</slot><source>a\b.dds</source></texture>
                <texture><slot>base_colour</slot><source>later.dds</source></texture>
                <texture><slot>empty</slot><source> </source></texture>
              </textures>
              <params />
            </material>
            """;
        ThreeKingdomsMaterialFile material = ThreeKingdomsMaterialFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "test.xml.material");
        Assert.Equal("test", material.Name);
        Assert.Equal("shaders/weighted.xml.shader", material.Shader);
        Assert.Equal("a/b.dds", material.Textures["base_colour"]);
        Assert.False(material.Textures.ContainsKey("empty"));
    }

    [Theory]
    [InlineData("<model>", false)]
    [InlineData("<wrong><geometry>x</geometry></wrong>", false)]
    [InlineData("<model><geometry>x</geometry><materials><material part_index=\"bad\" lod_index=\"0\">x</material></materials></model>", false)]
    [InlineData("<model version=\"2\"><geometry>x</geometry></model>", true)]
    public void InvalidWsmodelIsRejected(string xml, bool unsupportedVersion)
    {
        if (unsupportedVersion)
        {
            NotSupportedException error = Assert.Throws<NotSupportedException>(() => ReadWsmodel(xml));
            Assert.Contains("test.wsmodel", error.Message);
            return;
        }

        InvalidDataException invalidData = Assert.Throws<InvalidDataException>(() => ReadWsmodel(xml));
        Assert.Contains("test.wsmodel", invalidData.Message);
    }

    [Fact]
    public void MissingGeometryIsInvalidData()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ReadWsmodel("<model />"));
        Assert.Contains("test.wsmodel", error.Message);
    }

    [Fact]
    public void MalformedMaterialXmlIsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() => ThreeKingdomsMaterialFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("<material>")), "broken.xml.material"));
    }

    private static ThreeKingdomsWsModelFile ReadWsmodel(string xml)
    {
        return ThreeKingdomsWsModelFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), "test.wsmodel");
    }
}
