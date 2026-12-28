using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Mathematics;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Synthetic textures and a single quad for shader orientation and binding tests. Everything is
/// generated in memory; nothing loads from an installation.
/// </summary>
internal static class ShaderMaterialTestData
{
    /// <summary>Four distinct quadrants: image top-left red, top-right green, bottom-left blue, bottom-right yellow.</summary>
    public static byte[] QuadrantTga()
    {
        return Tga(4, 4, (x, y) => (x < 2, y < 2) switch
        {
            (true, true) => ((byte)255, (byte)0, (byte)0),
            (false, true) => ((byte)0, (byte)255, (byte)0),
            (true, false) => ((byte)0, (byte)0, (byte)255),
            _ => ((byte)255, (byte)255, (byte)0),
        });
    }

    /// <summary>4x4 texels with one colour per image row (top to bottom: red, green, blue, yellow), so vertical order is observable.</summary>
    public static byte[] BandsTga()
    {
        return Tga(4, 4, (_, y) => y switch
        {
            0 => ((byte)255, (byte)0, (byte)0),
            1 => ((byte)0, (byte)255, (byte)0),
            2 => ((byte)0, (byte)0, (byte)255),
            _ => ((byte)255, (byte)255, (byte)0),
        });
    }

    /// <summary>Encoded (0.5, 0.5, 1.0): a tangent-space normal that points straight out of the surface.</summary>
    public static byte[] FlatNormalTga()
    {
        return Tga(2, 2, (_, _) => (128, 128, 255));
    }

    /// <summary>
    /// Uncompressed 32-bit TGA. Rows are stored bottom-up, as the engine's TGA loader expects; pixel
    /// coordinates passed to <paramref name="pixel"/> are image coordinates with y = 0 at the top.
    /// </summary>
    public static byte[] Tga(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var bytes = new byte[18 + width * height * 4];
        bytes[2] = 2;
        bytes[12] = (byte)width;
        bytes[13] = (byte)(width >> 8);
        bytes[14] = (byte)height;
        bytes[15] = (byte)(height >> 8);
        bytes[16] = 32;
        bytes[17] = 8;

        var index = 18;
        for (var y = height - 1; y >= 0; y--)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = pixel(x, y);
                bytes[index++] = b;
                bytes[index++] = g;
                bytes[index++] = r;
                bytes[index++] = 255;
            }
        }

        return bytes;
    }

    /// <summary>Fixed-function material sampling one texture through Texture0 with the identity UV mapping.</summary>
    public static ImportedMaterial FixedFunction(string textureName)
    {
        var mapping = new ImportedTextureMapping(
            ImportedTextureMappingType.Uv,
            Vector2.Zero,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            speed: 0.1f,
            fps: 1.0f,
            log2Width: 1,
            stepsPerSecond: 0.0f);

        var shading = new ImportedFixedFunctionShading(
            diffuseLightingType: ImportedDiffuseLightingType.Modulate,
            specularEnabled: false,
            texturingEnabled: true,
            secondaryTextureColorBlend: ImportedSecondaryTextureBlend.Disable,
            secondaryTextureAlphaBlend: ImportedSecondaryTextureBlend.Disable,
            alphaTest: false,
            ambient: Vector3.Zero,
            diffuse: Vector3.One,
            specular: Vector3.Zero,
            emissive: Vector3.Zero,
            shininess: 1.0f,
            opacity: 1.0f,
            textureStageCount: 1,
            mapping,
            mapping);

        return new ImportedMaterial(
            ImportedMaterial.FixedFunctionFamily,
            ImportedCullMode.None,
            true,
            ImportedDepthComparison.LessEqual,
            false,
            ImportedBlendFactor.One,
            ImportedBlendFactor.Zero,
            ImportedBlendFactor.Zero,
            shading,
            [ImportedMaterialProperty.FromTextureName("Texture0", textureName)]);
    }

    /// <summary>NormalMapped material: DiffuseTexture and NormalMap, with the constants the shader reads.</summary>
    public static ImportedMaterial NormalMapped(string diffuseName, string normalName)
    {
        return new ImportedMaterial(
            "NormalMapped",
            ImportedCullMode.None,
            true,
            ImportedDepthComparison.LessEqual,
            false,
            ImportedBlendFactor.One,
            ImportedBlendFactor.Zero,
            ImportedBlendFactor.Zero,
            null,
            [
                ImportedMaterialProperty.FromTextureName("DiffuseTexture", diffuseName),
                ImportedMaterialProperty.FromTextureName("NormalMap", normalName),
                ImportedMaterialProperty.FromFloat("BumpScale", 1f),
                ImportedMaterialProperty.FromFloat("SpecularExponent", 1f),
                ImportedMaterialProperty.FromVector4("DiffuseColor", Vector4.One),
                ImportedMaterialProperty.FromVector4("AmbientColor", Vector4.Zero),
                ImportedMaterialProperty.FromVector4("SpecularColor", Vector4.Zero),
            ]);
    }

    /// <summary>Simple material: Texture_0 with a TexCoordTransform_0 of (scale.xy, offset.zw).</summary>
    public static ImportedMaterial Simple(string textureName, Vector4 texCoordTransform)
    {
        return new ImportedMaterial(
            "Simple",
            ImportedCullMode.None,
            true,
            ImportedDepthComparison.LessEqual,
            false,
            ImportedBlendFactor.One,
            ImportedBlendFactor.Zero,
            ImportedBlendFactor.Zero,
            null,
            [
                ImportedMaterialProperty.FromTextureName("Texture_0", textureName),
                ImportedMaterialProperty.FromVector4("ColorEmissive", Vector4.One),
                ImportedMaterialProperty.FromVector4("TexCoordTransform_0", texCoordTransform),
            ]);
    }

    /// <summary>
    /// Unit quad in the XZ plane facing -Y. Its top-left corner (x = 0, z = 1) carries UV (0, 1), so
    /// UV (0, 1) lands at the top-left of a camera at -Y with +Z up.
    /// </summary>
    public static ImportedModel QuadModel(ImportedMaterial material)
    {
        var positions = new[]
        {
            new Vector3(0, 0, 0),
            new Vector3(1, 0, 0),
            new Vector3(1, 0, 1),
            new Vector3(0, 0, 1),
        };

        var uvs = new[]
        {
            new Vector2(0, 0),
            new Vector2(1, 0),
            new Vector2(1, 1),
            new Vector2(0, 1),
        };

        var vertices = positions
            .Select(position => new ImportedVertex(position, -Vector3.UnitY, tangent: Vector3.UnitX, binormal: Vector3.UnitZ))
            .ToArray();

        var mesh = new ImportedMesh(
            vertices,
            [0, 1, 2, 0, 2, 3],
            new AxisAlignedBoundingBox(Vector3.Zero, new Vector3(1, 0, 1)),
            new BoundingSphere(new Vector3(0.5f, 0, 0.5f), 1.0f),
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: [material],
            meshParts:
            [
                new ImportedMeshPart(
                    uvs,
                    null,
                    startIndex: 0,
                    indexCount: 6,
                    blendEnabled: false,
                    materialIndex: 0),
            ]);

        var skeleton = new ImportedSkeleton(
            "QuadSkeleton",
            new[] { new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity) });

        return new ImportedModel(
            "QuadModel",
            skeleton,
            [new ImportedSubObject("Quad", "Quad", 0, mesh)],
            ImportedSkeletonOrigin.Embedded);
    }
}
