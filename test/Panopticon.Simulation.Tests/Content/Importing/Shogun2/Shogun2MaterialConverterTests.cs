using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class Shogun2MaterialConverterTests
{
    private const string Stem = "rigidmodels/buildings/textures/castle_01b";
    private static readonly byte[] Dummy = { 0 };

    [Fact]
    public void CompleteEditionSetBindsFourRolesWithExpectedRemaps()
    {
        var fileSystem = new MemoryFileSystem();
        AddSet(fileSystem, Stem, "_basecolor", "_mra", "_normal", "_colour_mask");
        var diagnostics = new Shogun2ImportDiagnostics();

        var material = Shogun2MaterialConverter.Convert(Stem, "castle", new AssetImportContext(fileSystem, null), diagnostics);

        var pbr = material.PbrMetallicRoughness!;
        Assert.Equal(Stem + "_basecolor.dds", pbr.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.Equal(ImportedTextureRole.BaseColor, pbr.BaseColorTexture.Role);
        Assert.Equal(ImportedChannelRemap.None, pbr.BaseColorTexture.ChannelRemap);

        Assert.Equal(Stem + "_mra.dds", pbr.MetallicRoughnessTexture!.ImageSource.VirtualPath);
        Assert.Equal(ImportedChannelRemap.None, pbr.MetallicRoughnessTexture.ChannelRemap);

        Assert.Equal(Stem + "_mra.dds", pbr.OcclusionTexture!.ImageSource.VirtualPath);
        Assert.Equal(ImportedTextureRole.Occlusion, pbr.OcclusionTexture.Role);
        Assert.Equal(ImportedChannelRemap.OcclusionFromAlpha, pbr.OcclusionTexture.ChannelRemap);

        Assert.Equal(Stem + "_normal.dds", pbr.NormalTexture!.ImageSource.VirtualPath);
        Assert.Equal(ImportedChannelRemap.NormalXInAlphaYInGreen, pbr.NormalTexture.ChannelRemap);

        Assert.Contains(diagnostics.Notes, n => n.Contains("colour mask recorded, not applied"));
        Assert.Equal(Stem, material.Properties.Single(p => p.Name == "Shogun2TextureStem").TextureName);
        Assert.Equal(ImportedMaterial.PbrMetallicRoughnessFamily, material.ShaderFamily);
    }

    [Fact]
    public void LegacyDiffuseStemBindsBaseColourOnly()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Stem + "_diffuse.dds", Dummy);

        var material = Shogun2MaterialConverter.Convert(
            Stem, "castle", new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics());

        var pbr = material.PbrMetallicRoughness!;
        Assert.Equal(Stem + "_diffuse.dds", pbr.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.Null(pbr.MetallicRoughnessTexture);
        Assert.Null(pbr.NormalTexture);
        Assert.Null(pbr.OcclusionTexture);
    }

    [Fact]
    public void FolderFormSlotResolvesWhenFolderHoldsTheSet()
    {
        const string slot = "rigidmodels/artillery/textures/armstrong_gun";
        var fileSystem = new MemoryFileSystem();
        AddSet(fileSystem, slot + "/armstrong_gun", "_basecolor", "_mra", "_normal");

        var stem = Shogun2MaterialConverter.ResolveSlotStem(slot, new AssetImportContext(fileSystem, null));

        Assert.Equal(slot + "/armstrong_gun", stem);
    }

    [Fact]
    public void PlainSlotResolvesWhenStemHasTheSet()
    {
        var fileSystem = new MemoryFileSystem();
        AddSet(fileSystem, Stem, "_basecolor", "_mra", "_normal");

        var stem = Shogun2MaterialConverter.ResolveSlotStem(Stem, new AssetImportContext(fileSystem, null));

        Assert.Equal(Stem, stem);
    }

    [Fact]
    public void MissingSetWarnsAndReturnsDefaultMaterial()
    {
        var diagnostics = new Shogun2ImportDiagnostics();

        var material = Shogun2MaterialConverter.Convert(
            Stem, "castle", new AssetImportContext(new MemoryFileSystem(), null), diagnostics);

        var pbr = material.PbrMetallicRoughness!;
        Assert.Null(pbr.BaseColorTexture);
        Assert.Null(pbr.MetallicRoughnessTexture);
        Assert.Null(pbr.NormalTexture);
        Assert.Null(pbr.OcclusionTexture);
        Assert.Equal(1.0f, pbr.MetallicFactor);
        Assert.Equal(1.0f, pbr.RoughnessFactor);
        Assert.Equal(ImportedAlphaMode.Opaque, pbr.AlphaMode);
        Assert.Contains(diagnostics.Warnings, w => w.Contains("default material used"));
    }

    private static void AddSet(MemoryFileSystem fileSystem, string stem, params string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            fileSystem.AddFile(stem + suffix + ".dds", Dummy);
        }
    }
}
