#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsVariantMeshDefinitionFileTests
{
    private const string Path = "test.variantmeshdefinition";

    [Fact]
    public void ReadsNestedMixedAndDuplicateEntriesInDocumentOrder()
    {
        const string xml = """
            <VARIANT_MESH>
              <META_DATA>equipment</META_DATA>
              <SLOT name="body">
                <VARIANT_MESH_REFERENCE definition="VariantMeshes\VariantMeshDefinitions\set_a\skin.VariantMeshDefinition" />
                <VARIANT_MESH model="VariantMeshes\x\a.wsmodel" mask0="3" mask1="0.5" mask2="x" />
                <VARIANT_MESH_REFERENCE definition="set_b.VariantMeshDefinition" />
              </SLOT>
              <SLOT name="body" attach_point="root">
                <VARIANT_MESH>
                  <META_DATA>  padded value  </META_DATA>
                  <SLOT name="inner">
                    <VARIANT_MESH model="inner.wsmodel" />
                  </SLOT>
                  <TINT red="0.1" green="0.2" blue="0.3" random_range="0.4" />
                </VARIANT_MESH>
              </SLOT>
              <TINT red="1" green="2" blue="3" random_range="4" />
            </VARIANT_MESH>
            """;

        ThreeKingdomsVariantMeshDefinitionFile file = Read(xml);

        Assert.Equal(Path, file.SourcePath);
        Assert.Equal(4, file.Nodes.Count);
        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Metadata("equipment"), file.Nodes[0]);

        var first = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(file.Nodes[1]);
        Assert.Equal("body", first.Name);
        Assert.Null(first.AttachPoint);
        Assert.Equal(3, first.Entries.Count);
        Assert.Equal(
            new ThreeKingdomsVariantMeshDefinitionFile.Reference("VariantMeshes/VariantMeshDefinitions/set_a/skin.VariantMeshDefinition"),
            first.Entries[0]);
        var middle = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(first.Entries[1]);
        Assert.Equal("VariantMeshes/x/a.wsmodel", middle.Model);
        Assert.Equal("3", middle.Mask0);
        Assert.Equal("0.5", middle.Mask1);
        Assert.Equal("x", middle.Mask2);
        Assert.Empty(middle.Nodes);
        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Reference("set_b.VariantMeshDefinition"), first.Entries[2]);

        var duplicate = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(file.Nodes[2]);
        Assert.Equal("body", duplicate.Name);
        Assert.Equal("root", duplicate.AttachPoint);
        var choice = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(Assert.Single(duplicate.Entries));
        Assert.Null(choice.Model);
        Assert.Null(choice.Mask0);
        Assert.Equal(3, choice.Nodes.Count);
        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Metadata("  padded value  "), choice.Nodes[0]);
        var inner = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(choice.Nodes[1]);
        Assert.Equal("inner", inner.Name);
        Assert.Equal("inner.wsmodel", Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(Assert.Single(inner.Entries)).Model);
        Assert.Equal(
            new ThreeKingdomsVariantMeshDefinitionFile.Tint("0.1", "0.2", "0.3", "0.4"),
            choice.Nodes[2]);

        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Tint("1", "2", "3", "4"), file.Nodes[3]);
    }

    [Fact]
    public void PreservesRawMaskAndTintValuesAndDoesNotInterpretThem()
    {
        const string xml = """
            <VARIANT_MESH>
              <SLOT name="s">
                <VARIANT_MESH mask0=" 2 " mask1="" mask2="-1" />
              </SLOT>
            </VARIANT_MESH>
            """;

        var choice = FirstChoice(Read(xml));

        Assert.Equal(" 2 ", choice.Mask0);
        Assert.Equal(string.Empty, choice.Mask1);
        Assert.Equal("-1", choice.Mask2);
    }

    [Fact]
    public void RootMaskAttributesAreKeptAndRootModelIsRejected()
    {
        ThreeKingdomsVariantMeshDefinitionFile file = Read("<VARIANT_MESH mask0=\"1\" mask2=\"\" />");

        Assert.Equal("1", file.Mask0);
        Assert.Null(file.Mask1);
        Assert.Equal(string.Empty, file.Mask2);
        Assert.Empty(file.Nodes);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read("<VARIANT_MESH model=\"m.wsmodel\" />"));
        Assert.Contains("unknown attribute 'model'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyAndMetadataOnlyChoicesAreValid()
    {
        const string xml = """
            <VARIANT_MESH>
              <SLOT name="s">
                <VARIANT_MESH />
                <VARIANT_MESH><META_DATA>only</META_DATA></VARIANT_MESH>
              </SLOT>
            </VARIANT_MESH>
            """;

        ThreeKingdomsVariantMeshDefinitionFile file = Read(xml);
        var slot = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(Assert.Single(file.Nodes));
        Assert.Equal(2, slot.Entries.Count);
        var empty = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(slot.Entries[0]);
        Assert.Null(empty.Model);
        Assert.Empty(empty.Nodes);
        var metadataOnly = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(slot.Entries[1]);
        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Metadata("only"), Assert.Single(metadataOnly.Nodes));
    }

    [Fact]
    public void CommentsAreIgnoredAndMetadataTextIsKept()
    {
        const string xml = """
            <VARIANT_MESH>
              <!-- note -->
              <META_DATA>audio_element:Element_Wood</META_DATA>
            </VARIANT_MESH>
            """;

        ThreeKingdomsVariantMeshDefinitionFile file = Read(xml);

        Assert.Equal(new ThreeKingdomsVariantMeshDefinitionFile.Metadata("audio_element:Element_Wood"), Assert.Single(file.Nodes));
    }

    [Fact]
    public void ReferencesAndModelsAreNormalized()
    {
        const string xml = """
            <VARIANT_MESH>
              <SLOT name="s">
                <VARIANT_MESH model="  a\b\c.wsmodel  " />
                <VARIANT_MESH_REFERENCE definition="  x\y.VariantMeshDefinition " />
              </SLOT>
            </VARIANT_MESH>
            """;

        var slot = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(Assert.Single(Read(xml).Nodes));
        Assert.Equal("a/b/c.wsmodel", Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(slot.Entries[0]).Model);
        Assert.Equal("x/y.VariantMeshDefinition", Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Reference>(slot.Entries[1]).Definition);
    }

    [Theory]
    [InlineData("<VARIANT_MESH>")]
    [InlineData("")]
    [InlineData("<VARIANT_MESH><SLOT name=\"a\"></VARIANT_MESH>")]
    public void MalformedXmlIsInvalidDataNamingPath(string xml)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));
        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<SLOT name=\"a\" />")]
    [InlineData("<VARIANT_MESH_REFERENCE definition=\"x\" />")]
    [InlineData("<model />")]
    public void WrongRootIsInvalidData(string xml)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));
        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains("VARIANT_MESH", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH><SLOT name=\"\" /></VARIANT_MESH>")]
    [InlineData("<VARIANT_MESH><SLOT name=\"   \" /></VARIANT_MESH>")]
    [InlineData("<VARIANT_MESH><SLOT /></VARIANT_MESH>")]
    public void BlankOrMissingSlotNameIsInvalidDataNamingPath(string xml)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));
        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains("root", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownElementNamesSlotContext()
    {
        const string xml = """
            <VARIANT_MESH>
              <SLOT name="belt">
                <VARIANT_MESH>
                  <SLOT name="inner">
                    <BOGUS />
                  </SLOT>
                </VARIANT_MESH>
              </SLOT>
            </VARIANT_MESH>
            """;

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains("slot 'belt' > entry 1 > slot 'inner'", error.Message, StringComparison.Ordinal);
        Assert.Contains("BOGUS", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH><BOGUS /></VARIANT_MESH>", "root")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><META_DATA>x</META_DATA></SLOT></VARIANT_MESH>", "slot 's'")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><TINT red=\"1\" green=\"1\" blue=\"1\" random_range=\"1\" /></SLOT></VARIANT_MESH>", "slot 's'")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH_REFERENCE definition=\"x\"><VARIANT_MESH /></VARIANT_MESH_REFERENCE></SLOT></VARIANT_MESH>", "slot 's' > entry 1")]
    [InlineData("<VARIANT_MESH><VARIANT_MESH_REFERENCE definition=\"x\" /></VARIANT_MESH>", "root")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH><VARIANT_MESH /></VARIANT_MESH></SLOT></VARIANT_MESH>", "slot 's' > entry 1")]
    public void UnknownStructureFailsWithContext(string xml, string expectedContext)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedContext, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH bogus=\"1\" />", "bogus")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\" bogus=\"1\" /></VARIANT_MESH>", "bogus")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH model=\"m\" weight=\"2\" /></SLOT></VARIANT_MESH>", "weight")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH_REFERENCE definition=\"x\" model=\"m\" /></SLOT></VARIANT_MESH>", "model")]
    [InlineData("<VARIANT_MESH><META_DATA bogus=\"1\">x</META_DATA></VARIANT_MESH>", "bogus")]
    public void UnknownAttributeFailsWithContext(string xml, string attribute)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains($"unknown attribute '{attribute}'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH model=\"  \" /></SLOT></VARIANT_MESH>", "model")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH_REFERENCE definition=\"\" /></SLOT></VARIANT_MESH>", "definition")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH_REFERENCE /></SLOT></VARIANT_MESH>", "definition")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\" attach_point=\" \" /></VARIANT_MESH>", "attach_point")]
    public void BlankOrMissingPathAndAttachValuesFail(string xml, string attribute)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
        Assert.Contains(attribute, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH><TINT green=\"1\" blue=\"1\" random_range=\"1\" /></VARIANT_MESH>", "red")]
    [InlineData("<VARIANT_MESH><TINT red=\"1\" green=\"1\" blue=\"1\" /></VARIANT_MESH>", "random_range")]
    public void TintMissingAttributeFails(string xml, string attribute)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains($"missing attribute '{attribute}'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<VARIANT_MESH>stray</VARIANT_MESH>")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\">stray<VARIANT_MESH /></SLOT></VARIANT_MESH>")]
    [InlineData("<VARIANT_MESH><SLOT name=\"s\"><VARIANT_MESH_REFERENCE definition=\"x\">stray</VARIANT_MESH_REFERENCE></SLOT></VARIANT_MESH>")]
    public void NonWhitespaceTextOutsideMetadataFails(string xml)
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(xml));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataWithChildElementFails()
    {
        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            Read("<VARIANT_MESH><META_DATA><X /></META_DATA></VARIANT_MESH>"));

        Assert.Contains("META_DATA must not contain elements", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ThreeKingdomsVariantMeshDefinitionFile.Read(null!, Path));
        Assert.Throws<ArgumentNullException>(() => ThreeKingdomsVariantMeshDefinitionFile.Read(new MemoryStream(), null!));
    }

    private static ThreeKingdomsVariantMeshDefinitionFile.Choice FirstChoice(ThreeKingdomsVariantMeshDefinitionFile file)
    {
        var slot = Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Slot>(Assert.Single(file.Nodes));
        return Assert.IsType<ThreeKingdomsVariantMeshDefinitionFile.Choice>(Assert.Single(slot.Entries));
    }

    private static ThreeKingdomsVariantMeshDefinitionFile Read(string xml)
    {
        return ThreeKingdomsVariantMeshDefinitionFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), Path);
    }
}
