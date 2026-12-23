using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Faction colour tables, lookup precedence, blend resolution, cache keys, and the material bake, all in memory.
/// The triples here are synthetic except the Takeda row, which matches the install (see the install test).
/// </summary>
public sealed class Shogun2FactionColourTests
{
    private const string FactionTable = @"db\faction_uniform_colours_tables\faction_uniform_colours";
    private const string UniformTable = @"db\uniform_to_faction_colours_tables\uniform_to_faction_colours";
    private const string Unit = "Default_Yari_Ashigaru";
    private const string OverrideUniform = "Samurai_Override_Test";
    private const string MeshA = "variantmodels/unitparts/a/mesh.variant_part_mesh";
    private const string MeshB = "variantmodels/unitparts/b/mesh.variant_part_mesh";
    private const string Stem = "variantmodels/tex/stem";
    private static readonly byte[] Flat = { 128, 128, 255 };
    private static readonly byte[] White = { 255, 255, 255, 255 };
    private static readonly byte[] RedMask = { 255, 0, 0, 255 };

    private static readonly Shogun2FactionColours Takeda = new(
        "takeda",
        new Shogun2ColourTriple(195, 0, 0),
        new Shogun2ColourTriple(120, 0, 0),
        new Shogun2ColourTriple(25, 25, 25));

    private static readonly Shogun2FactionColours Oda = new(
        "oda",
        new Shogun2ColourTriple(0, 0, 0),
        new Shogun2ColourTriple(255, 191, 0),
        new Shogun2ColourTriple(140, 73, 255));

    [Fact]
    public void FactionTableParsesToItsEndWithTheSchema()
    {
        var bytes = SyntheticDbTableBuilder.Build(Shogun2DbSchema.FactionUniformColours, FactionRows(), guid: null, version: null);

        var table = DbTable.Read(new MemoryStream(bytes), FactionTable, Shogun2DbSchema.FactionUniformColours);

        Assert.Equal(0, table.Version);
        Assert.Equal(2, table.RowCount);
        Assert.Equal("oda", table.Rows[1].Get<string>("faction"));
        Assert.Equal(255, table.Rows[1].Get<int>("Colour1R"));
    }

    [Fact]
    public void UniformTableParsesToItsEndWithTheSchema()
    {
        var bytes = SyntheticDbTableBuilder.Build(Shogun2DbSchema.UniformToFactionColours, UniformRows(), guid: null, version: 2);

        var table = DbTable.Read(new MemoryStream(bytes), UniformTable, Shogun2DbSchema.UniformToFactionColours);

        Assert.Equal(2, table.Version);
        Assert.Equal(3, table.RowCount);
        Assert.Equal("officer", table.Rows[0].Get<string>("role"));
        Assert.Null(table.Rows[2].Get<string?>("faction"));
        Assert.Equal("musician", table.Rows[2].Get<string>("role"));
    }

    [Fact]
    public void ResolveUsesTheFactionRowWhenNoOverrideExists()
    {
        var fileSystem = Tables();

        var colours = Shogun2FactionColours.Resolve(fileSystem, "takeda", Unit, "soldier");

        Assert.NotNull(colours);
        Assert.Equal(Takeda, colours);
        Assert.Equal("takeda|195,0,0|120,0,0|25,25,25", colours!.Key);
    }

    [Fact]
    public void UniformOverrideWinsOverTheFactionRow()
    {
        var fileSystem = Tables();

        var colours = Shogun2FactionColours.Resolve(fileSystem, "takeda", OverrideUniform, "officer");

        Assert.NotNull(colours);
        Assert.Equal(new Shogun2ColourTriple(9, 8, 7), colours!.Colour0);
        Assert.Equal(new Shogun2ColourTriple(6, 5, 4), colours.Colour1);
        Assert.Equal(new Shogun2ColourTriple(3, 2, 1), colours.Colour2);
        Assert.Equal("takeda", colours.FactionKey);
    }

    [Fact]
    public void OverrideWithAnotherFactionDoesNotApply()
    {
        var fileSystem = Tables();

        // The override row names faction "oda"; takeda falls back to its own faction row.
        var colours = Shogun2FactionColours.Resolve(fileSystem, "takeda", OverrideUniform, "standard_bearer");

        Assert.NotNull(colours);
        Assert.Equal(Takeda, colours);
    }

    [Fact]
    public void NullFactionOverrideAppliesToEveryFaction()
    {
        var fileSystem = Tables();

        var colours = Shogun2FactionColours.Resolve(fileSystem, "oda", OverrideUniform, "musician");

        Assert.NotNull(colours);
        Assert.Equal(new Shogun2ColourTriple(4, 4, 4), colours!.Colour0);
        Assert.Equal("oda", colours.FactionKey);
    }

    [Fact]
    public void MissingRowsReturnNullWithAWarning()
    {
        var fileSystem = Tables();
        var diagnostics = new Shogun2ImportDiagnostics();

        var colours = Shogun2FactionColours.Resolve(fileSystem, "nobody", Unit, "soldier", diagnostics);

        Assert.Null(colours);
        Assert.Single(diagnostics.Warnings);
        Assert.Contains("nobody", diagnostics.Warnings[0]);
    }

    [Fact]
    public void PartWithoutFactionColourParameterGetsTheDefaultOnBlend()
    {
        var file = VmpfFile.Read(new MemoryStream(RigidPart(vec4: null)), MeshA);

        Assert.Equal(Vector3.One, VmpfPartImporter.ResolveBlend(file));
    }

    [Fact]
    public void FactionColourParameterSuppliesTheBlendAndIgnoresFacAndFacti()
    {
        var vec4 = new[]
        {
            ("faction_col", new Vector4(1f, 0f, 1f, 0.5f)),
            ("fac", new Vector4(0f, 0f, 0f, 0f)),
            ("facti", new Vector4(0f, 1f, 0f, 0f)),
        };
        var file = VmpfFile.Read(new MemoryStream(RigidPart(vec4)), MeshA);

        Assert.Equal(new Vector3(1f, 0f, 1f), VmpfPartImporter.ResolveBlend(file));
    }

    [Fact]
    public void PartCacheSeparatesFactionsAndReusesTheSameFaction()
    {
        var context = new AssetImportContext(MemoryPackage(), null);
        var cache = new Shogun2PartCache();

        var takeda = cache.GetOrImport(MeshA, Stem, context, Takeda);
        var oda = cache.GetOrImport(MeshA, Stem, context, Oda);
        var takedaAgain = cache.GetOrImport(MeshA, Stem, context, Takeda);

        Assert.Equal(2, cache.Imports);
        Assert.Equal(1, cache.Hits);
        Assert.Equal(2, cache.Count);
        Assert.Same(takeda, takedaAgain);
        Assert.NotSame(takeda, oda);
        Assert.NotEqual(BaseColourBytes(takeda), BaseColourBytes(oda));
    }

    [Fact]
    public void TintBakesOncePerStemAndTriplesAcrossMeshes()
    {
        var context = new AssetImportContext(MemoryPackage(), null);
        var cache = new Shogun2PartCache();

        cache.GetOrImport(MeshA, Stem, context, Takeda);
        cache.GetOrImport(MeshB, Stem, context, Takeda);

        Assert.Equal(2, cache.Imports);
        Assert.Equal(1, cache.TintBakes.Bakes);
        Assert.Equal(1, cache.TintBakes.Hits);
    }

    [Fact]
    public void MaterialBakesTheMaskIntoTheBaseColourAsAnEmbeddedPng()
    {
        var diagnostics = new Shogun2ImportDiagnostics();

        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(MaskedPackage(RedMask), null), diagnostics,
            extraProperties: null, factionColours: Takeda, blend: Vector3.One, bakeCache: new Shogun2TintBakeCache());

        var binding = material.PbrMetallicRoughness!.BaseColorTexture!;
        Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, binding.ImageSource.Kind);
        Assert.Equal(new[] { 195, 0, 0 }, DecodeRgb(binding.ImageSource));
        Assert.True(BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName));
        Assert.Equal("takeda", material.Properties.Single(p => p.Name == Shogun2MaterialConverter.TintFactionPropertyName).TextureName);
    }

    [Fact]
    public void TintedVariantMaterialStaysAlphaMaskedAtVariantCutoff()
    {
        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(MaskedPackage(RedMask), null), new Shogun2ImportDiagnostics(),
            extraProperties: null, alphaClip: true, factionColours: Takeda, blend: Vector3.One, bakeCache: new Shogun2TintBakeCache());

        var pbr = material.PbrMetallicRoughness!;
        Assert.True(BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName));
        Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, pbr.BaseColorTexture!.ImageSource.Kind);
        Assert.Equal(ImportedAlphaMode.Mask, pbr.AlphaMode);
        Assert.Equal(128f / 255f, pbr.AlphaCutoff);
    }

    [Fact]
    public void MaterialWithoutAMaskIsNotTinted()
    {
        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(PackWithBaseOnly(), null), new Shogun2ImportDiagnostics(),
            extraProperties: null, factionColours: Takeda, blend: Vector3.One, bakeCache: new Shogun2TintBakeCache());

        Assert.Equal(ImportedImageSourceKind.VirtualPath, material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.Kind);
        Assert.False(BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName));
    }

    [Fact]
    public void MaterialWithZeroBlendIsNotTinted()
    {
        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(MaskedPackage(RedMask), null), new Shogun2ImportDiagnostics(),
            extraProperties: null, factionColours: Takeda, blend: Vector3.Zero, bakeCache: new Shogun2TintBakeCache());

        Assert.Equal(ImportedImageSourceKind.VirtualPath, material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.Kind);
        Assert.False(BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName));
    }

    [Fact]
    public void LegacyDiffuseStemIsNotTinted()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Stem + "_diffuse.dds", Png(1, 1, White));
        fileSystem.AddFile(Stem + "_colour_mask.dds", Png(1, 1, RedMask));

        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics(),
            extraProperties: null, factionColours: Takeda, blend: Vector3.One, bakeCache: new Shogun2TintBakeCache());

        Assert.Equal(Stem + "_diffuse.dds", material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.False(BoolProperty(material, Shogun2MaterialConverter.TintAppliedPropertyName));
    }

    [Fact]
    public void WithoutFactionColoursTheMaskIsRecordedAndNoTintPropertyIsAdded()
    {
        var diagnostics = new Shogun2ImportDiagnostics();

        var material = Shogun2MaterialConverter.Convert(
            Stem, "mesh", new AssetImportContext(MaskedPackage(RedMask), null), diagnostics);

        Assert.Contains(diagnostics.Notes, note => note.Contains("colour mask recorded, not applied"));
        Assert.Equal(ImportedImageSourceKind.VirtualPath, material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.Kind);
        Assert.DoesNotContain(material.Properties, p => p.Name == Shogun2MaterialConverter.TintAppliedPropertyName);
    }

    private static MemoryFileSystem Tables()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(FactionTable, SyntheticDbTableBuilder.Build(Shogun2DbSchema.FactionUniformColours, FactionRows(), guid: null, version: null));
        fileSystem.AddFile(UniformTable, SyntheticDbTableBuilder.Build(Shogun2DbSchema.UniformToFactionColours, UniformRows(), guid: null, version: 2));
        return fileSystem;
    }

    private static object?[][] FactionRows()
    {
        return
        [
            new object?[] { "takeda", 195, 0, 0, 120, 0, 0, 25, 25, 25 },
            new object?[] { "oda", 0, 0, 0, 255, 191, 0, 140, 73, 255 },
        ];
    }

    private static object?[][] UniformRows()
    {
        return
        [
            new object?[] { OverrideUniform, "takeda", 9, 8, 7, 6, 5, 4, 3, 2, 1, "officer" },
            new object?[] { OverrideUniform, "oda", 0, 0, 0, 0, 0, 0, 0, 0, 0, "standard_bearer" },
            new object?[] { OverrideUniform, null, 4, 4, 4, 4, 4, 4, 4, 4, 4, "musician" },
        ];
    }

    private static byte[] RigidPart((string Name, Vector4 Value)[]? vec4)
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(new Vector3(1, 2, 3), Flat, Flat, Flat, Vector2.Zero);
        return SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 0,
            Parts = new[] { new SyntheticVmpfPart { VertexBlock = vertex, Indices = new ushort[] { 0, 0, 0 } } },
            Vector4Parameters = vec4 ?? System.Array.Empty<(string Name, Vector4 Value)>(),
        });
    }

    private static MemoryFileSystem MemoryPackage()
    {
        var fileSystem = new MemoryFileSystem();
        foreach (var mesh in new[] { MeshA, MeshB })
        {
            fileSystem.AddFile(mesh, RigidPart(vec4: null));
        }

        fileSystem.AddFile(Stem + "_basecolor.dds", Png(1, 1, White));
        fileSystem.AddFile(Stem + "_colour_mask.dds", Png(1, 1, RedMask));
        return fileSystem;
    }

    private static MemoryFileSystem MaskedPackage(byte[] mask)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Stem + "_basecolor.dds", Png(1, 1, White));
        fileSystem.AddFile(Stem + "_colour_mask.dds", Png(1, 1, mask));
        return fileSystem;
    }

    private static MemoryFileSystem PackWithBaseOnly()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Stem + "_basecolor.dds", Png(1, 1, White));
        return fileSystem;
    }

    private static byte[] BaseColourBytes(ImportedModel model)
    {
        var mesh = (ImportedMesh)model.SubObjects.Single().RenderObject;
        var source = mesh.Materials.Single().PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
        return source.Kind == ImportedImageSourceKind.EmbeddedBytes
            ? source.EmbeddedBytes.ToArray()
            : System.Text.Encoding.UTF8.GetBytes(source.VirtualPath);
    }

    private static int[] DecodeRgb(ImportedImageSource source)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(source.EmbeddedBytes.ToArray());
        var pixel = image[0, 0];
        return [pixel.R, pixel.G, pixel.B];
    }

    private static bool BoolProperty(ImportedMaterial material, string name)
    {
        return material.Properties.Single(p => p.Name == name).BoolValue;
    }

    private static byte[] Png(int width, int height, byte[] rgbaPixel)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            System.Array.Copy(rgbaPixel, 0, pixels, i, 4);
        }

        using var image = SixLabors.ImageSharp.Image.LoadPixelData<SixLabors.ImageSharp.PixelFormats.Rgba32>(pixels, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        return stream.ToArray();
    }
}
