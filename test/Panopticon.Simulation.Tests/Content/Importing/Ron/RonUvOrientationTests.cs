#nullable enable

using System;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.Content.Loaders;
using Panopticon.Data.Tga;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Focused regression tests for the RoN BH3 texture coordinate orientation and the TGA row and
/// sample convention (user-reported texture mapping defect). Coverage: raw BH3 UVs stored
/// parallel to the vertex arrays; the importer writes (u, 1 - v) per the reference BH3 tool note
/// "1.0 - v to match 3ds Max", so the engine shader flip applied exactly once at sampling
/// recovers the authored position; the TGA decoder emits top-down rows from the bottom-origin
/// file with no second flip; an end-to-end software sample over an asymmetric 2x2 texture lands
/// each vertex on its authored top or bottom texel. Expected values are hand-written literals,
/// independent of the builder and the reader. The importer-facing tests are red against the
/// raw-passthrough importer and pass once the importer applies the single v complement.
/// </summary>
public sealed class RonUvOrientationTests
{
    private const string ModelPath = "art/uv_orientation.bh3";
    private const string TexturePath = "art/uv_orientation_base.tga";
    private const string UnitKey = "UV-ORIENT";

    // Stored BH3 UVs, top-origin convention: v = 0 is the image top. Array index equals the
    // vertex index; literals 0.25 and 0.75 are exact in binary32 so the complement 1 - v is
    // also exact and the assertions can use exact equality.
    private static readonly Vector2[] StoredUv =
    {
        new(0.25f, 0.25f), // vertex 0: authored top-left
        new(0.75f, 0.25f), // vertex 1: authored top-right
        new(0.75f, 0.75f), // vertex 2: authored bottom-right
        new(0.25f, 0.75f), // vertex 3: authored bottom-left
    };

    // Expected imported UVs: u unchanged, v complemented.
    private static readonly Vector2[] ImportedUv =
    {
        new(0.25f, 0.75f),
        new(0.75f, 0.75f),
        new(0.75f, 0.25f),
        new(0.25f, 0.25f),
    };

    private static readonly ushort[] StoredIndices = { 0, 1, 2, 0, 2, 3 };

    // Authored texel per vertex: the logical 2x2 image is red green on the top row and
    // blue white on the bottom row, all opaque.
    private static readonly (byte R, byte G, byte B, byte A)[] AuthoredTexel =
    {
        (255, 0, 0, 255), // vertex 0: top-left, red
        (0, 255, 0, 255), // vertex 1: top-right, green
        (255, 255, 255, 255), // vertex 2: bottom-right, white
        (0, 0, 255, 255), // vertex 3: bottom-left, blue
    };

    // Engine-side decode of the bottom-origin file: rows already flipped to top-down.
    private static readonly byte[] DecodedTopDownRgba =
    {
        255, 0, 0, 255, // decoded row 0, col 0: logical top-left, red
        0, 255, 0, 255, // decoded row 0, col 1: logical top-right, green
        0, 0, 255, 255, // decoded row 1, col 0: logical bottom-left, blue
        255, 255, 255, 255, // decoded row 1, col 1: logical bottom-right, white
    };

    [Fact]
    public void RawBh3_StoresUvParallelToVertices_Verbatim()
    {
        // Source convention pinned before the importer: chunk 4 holds one uv per vertex in
        // vertex order and the reader returns it verbatim. This stays green across the
        // orientation fix, which belongs to the importer, not the reader.
        var file = Bh3File.Read(ModelBytes());
        var uv = file.Mesh.TextureCoordinates;
        Assert.Equal(4, uv.Length);
        for (var i = 0; i < StoredUv.Length; i++)
        {
            Assert.Equal(StoredUv[i], uv.Span[i]);
        }
    }

    [Fact]
    public void Importer_WritesUUnchangedAndVComplement_ForTriangleCorners()
    {
        // Red against the raw-passthrough importer: until the importer applies the reference
        // "1.0 - v" flip, imported v is the stored top-origin value and this fails at vertex 0.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, ModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var model = new RonModelImporter(diagnostics).ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Empty(diagnostics.Entries);

        var part = Assert.Single(Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject).MeshParts);
        var imported = part.TextureCoordinates0!;
        Assert.Equal(4, imported.Count);
        for (var i = 0; i < ImportedUv.Length; i++)
        {
            Assert.Equal(ImportedUv[i].X, imported[i].X); // u passes through unchanged
            Assert.Equal(ImportedUv[i].Y, imported[i].Y); // v is the stored complement
        }

        // Triangle corners through the stored indices: triangle (0, 1, 2) and triangle (0, 2, 3).
        Assert.Equal(ImportedUv[0], imported[StoredIndices[0]]);
        Assert.Equal(ImportedUv[1], imported[StoredIndices[1]]);
        Assert.Equal(ImportedUv[2], imported[StoredIndices[2]]);
        Assert.Equal(ImportedUv[0], imported[StoredIndices[3]]);
        Assert.Equal(ImportedUv[2], imported[StoredIndices[4]]);
        Assert.Equal(ImportedUv[3], imported[StoredIndices[5]]);
    }

    [Theory]
    [InlineData(TgaImageType.UncompressedRgb)]
    [InlineData(TgaImageType.RunLengthEncodedRgb)]
    public void TgaDecode_FlipsBottomOriginFileToTopDownRows_WithoutSecondFlip(TgaImageType imageType)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, ModelBytes());
        fileSystem.AddFile(TexturePath, BottomUpTruecolorTga(imageType));
        var model = new RonModelImporter().ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var source = Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
        var decoded = ImportedImageDecoder.Decode(source, fileSystem);

        // The engine-side decode of the bottom-origin file is already the top-down image: the
        // row flip happens exactly once here and never again downstream.
        Assert.Equal(2, decoded.Width);
        Assert.Equal(2, decoded.Height);
        Assert.Equal(DecodedTopDownRgba, decoded.RgbaPixels.ToArray());
    }

    [Theory]
    [InlineData(TgaImageType.UncompressedRgb)]
    [InlineData(TgaImageType.RunLengthEncodedRgb)]
    public void ImportedUv_SampledThroughEngineShaderFlip_LandsOnAuthoredTopBottomTexel(TgaImageType imageType)
    {
        // Red against the raw-passthrough importer: raw top-origin v under the shader flip
        // samples the opposite row, so vertex 0 reads blue instead of its authored red.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, ModelBytes());
        fileSystem.AddFile(TexturePath, BottomUpTruecolorTga(imageType));
        var model = new RonModelImporter().ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var part = Assert.Single(mesh.MeshParts);
        var importedUv = part.TextureCoordinates0!;
        var source = Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
        var decoded = ImportedImageDecoder.Decode(source, fileSystem);

        for (var i = 0; i < AuthoredTexel.Length; i++)
        {
            var sampled = SampleNearestShaderFlip(decoded, importedUv[i]);
            Assert.Equal(AuthoredTexel[i].R, sampled.R);
            Assert.Equal(AuthoredTexel[i].G, sampled.G);
            Assert.Equal(AuthoredTexel[i].B, sampled.B);
            Assert.Equal(AuthoredTexel[i].A, sampled.A);
        }
    }

    /// <summary>
    /// Nearest texel for one imported uv, mirroring PbrMetallicRoughness.frag SelectUV: the
    /// shader samples (u, 1 - v), so the row over the top-down decoded rows is
    /// floor((1 - imported.y) * height) and the column is floor(imported.x * width).
    /// </summary>
    private static (byte R, byte G, byte B, byte A) SampleNearestShaderFlip(DecodedImportedImage image, Vector2 imported)
    {
        var x = Math.Clamp((int)MathF.Floor(imported.X * image.Width), 0, image.Width - 1);
        var y = Math.Clamp((int)MathF.Floor((1f - imported.Y) * image.Height), 0, image.Height - 1);
        var span = image.RgbaPixels.Span;
        var offset = ((y * image.Width) + x) * 4;
        return (span[offset], span[offset + 1], span[offset + 2], span[offset + 3]);
    }

    private static byte[] ModelBytes()
    {
        var positions = new[]
        {
            new Vector4(0f, 0f, 0f, 1f),
            new Vector4(1f, 0f, 0f, 1f),
            new Vector4(1f, 1f, 0f, 1f),
            new Vector4(0f, 1f, 1f, 1f),
        };
        var normals = new[]
        {
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
            new Vector3(0f, 0f, 1f),
        };
        return SyntheticBh3Builder.Model(
            SyntheticBh3Builder.MeshChunk(
                SyntheticBh3Builder.PositionsChunk(positions),
                SyntheticBh3Builder.NormalsChunk(normals),
                SyntheticBh3Builder.UvChunk(StoredUv),
                SyntheticBh3Builder.IndexChunk(StoredIndices)),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("root", 0, 4, new Quaternion(0f, 0f, 0f, 1f), new Vector3(0f, 0f, 0f))));
    }

    /// <summary>
    /// One 2x2 32-bit truecolour TGA of the logical image red green / blue white, stored
    /// bottom-up: file row 0 is the logical bottom row. The uncompressed and RLE variants carry
    /// identical pixel bytes; RLE wraps them in one raw packet over all four pixels.
    /// </summary>
    private static byte[] BottomUpTruecolorTga(TgaImageType imageType)
    {
        var pixels = new byte[]
        {
            255, 0, 0, 255, // file row 0 left: BGRA blue, logical bottom-left
            255, 255, 255, 255, // file row 0 right: BGRA white, logical bottom-right
            0, 0, 255, 255, // file row 1 left: BGRA red, logical top-left
            0, 255, 0, 255, // file row 1 right: BGRA green, logical top-right
        };

        var payloadLength = imageType == TgaImageType.RunLengthEncodedRgb ? 1 + pixels.Length : pixels.Length;
        var bytes = new byte[18 + payloadLength];
        bytes[2] = (byte)imageType;
        bytes[12] = 2; // width
        bytes[14] = 2; // height
        bytes[16] = 32; // pixel depth
        bytes[17] = 0x08; // bottom-up origin, 8 alpha bits
        if (imageType == TgaImageType.RunLengthEncodedRgb)
        {
            bytes[18] = 0x03; // raw packet covering all four pixels
            Buffer.BlockCopy(pixels, 0, bytes, 19, pixels.Length);
        }
        else
        {
            Buffer.BlockCopy(pixels, 0, bytes, 18, pixels.Length);
        }

        return bytes;
    }

    private static RonUnitBinding Binding(float scale)
    {
        return new RonUnitBinding(
            UnitKey,
            ModelPath,
            ResolvedModelPath: null,
            TexturePath,
            ResolvedTexturePath: null,
            scale,
            Skeleton: null,
            Animations: [],
            BoundingVolumes: null,
            Events: []);
    }
}
