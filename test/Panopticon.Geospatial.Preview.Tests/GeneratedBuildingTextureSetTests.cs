#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Preview;
using Panopticon.Graphics.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Veldrid.ImageSharp;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedBuildingTextureSetTests
{
    [Fact]
    public void TryLoad_CarriesFourBaseColorMapsProvenanceAndEightBindings()
    {
        using var fixture = MaterialFixture.Create();
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var set, out var error), error);
        Assert.NotNull(set);
        Assert.Equal(5, set!.Files.Count);
        Assert.Equal(4, set.Files.Take(4).Count(file => file.Width == 1024 && file.Height == 1024 && file.Bytes.Length == 4_194_304));
        Assert.Equal(64, fixture.SourceDimensions[0].Width);
        Assert.Equal(32, fixture.SourceDimensions[0].Height);
        Assert.Equal("provenance.json", set.Files[4].Name);
        Assert.All(set.Files, file => Assert.Equal(MapPackageFormat.BuildingTexturePath(file.Name), file.Path));
        using var provenance = JsonDocument.Parse(set.Files[4].Bytes);
        var root = provenance.RootElement;
        Assert.Equal("CC0-1.0", root.GetProperty("license").GetString());
        Assert.Equal(MaterialFixture.LicenseText, root.GetProperty("licenseText").GetString());
        var textures = root.GetProperty("textures").EnumerateArray().ToArray();
        Assert.Equal(4, textures.Length);
        for (var index = 0; index < 4; index++)
        {
            Assert.Equal(Hash(fixture.ImageBytes[index]), textures[index].GetProperty("sourceSha256").GetString());
            Assert.Equal(Hash(set.Files[index].Bytes), textures[index].GetProperty("sha256").GetString());
        }

        var conversion = root.GetProperty("conversion");
        Assert.Equal("whole image resampled to a square tile, Lanczos3", conversion.GetProperty("method").GetString());
        Assert.Equal(1024, conversion.GetProperty("size").GetInt32());
        Assert.Equal(8, set.Bindings.Count);
        var names = new[] { "wall_plaster.rgba8", "wall_brick.rgba8", "wall_plaster.rgba8", "wall_brick.rgba8", "roof_slate.rgba8", "roof_clay.rgba8", "roof_slate.rgba8", "roof_clay.rgba8" };
        for (var index = 0; index < 8; index++)
        {
            Assert.Equal(index, set.Bindings[index].MaterialVariant);
            Assert.Equal(names[index], set.Bindings[index].Texture);
            Assert.Equal(index < 4 ? 2.5 : index is 4 or 6 ? 1.5 : 1.0, set.Bindings[index].TileSizeMeters);
        }

        Assert.Equal(new[] { 2.5, 2.5, 2.5, 2.5, 1.5, 1.0, 1.5, 1.0 },
            set.Bindings.Select(binding => binding.TileSizeMeters));
        var provenanceBindings = root.GetProperty("bindings").EnumerateArray().ToArray();
        Assert.Equal(8, provenanceBindings.Length);
        Assert.All(provenanceBindings, binding => Assert.True(binding.TryGetProperty("tileSizeMeters", out _)));
        Assert.All(provenanceBindings, binding =>
        {
            Assert.False(binding.TryGetProperty("tintRed", out _));
            Assert.False(binding.TryGetProperty("ambientFraction", out _));
        });
    }

    [Fact]
    public void TryLoad_IsDeterministic()
    {
        using var fixture = MaterialFixture.Create();
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var first, out _));
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var second, out _));
        Assert.Equal(first!.Files.Select(file => file.Bytes), second!.Files.Select(file => file.Bytes));
    }

    [Fact]
    public void SolidColourSource_KeepsItsBaseColourAndUsesTheVariantTileSize()
    {
        using var fixture = MaterialFixture.Create();
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var set, out _));
        var bytes = set!.Files[0].Bytes;
        for (var offset = 0; offset < bytes.Length; offset += 4)
        {
            Assert.InRange(Math.Abs(bytes[offset] - fixture.Colours[0].R), 0, 1);
            Assert.InRange(Math.Abs(bytes[offset + 1] - fixture.Colours[0].G), 0, 1);
            Assert.InRange(Math.Abs(bytes[offset + 2] - fixture.Colours[0].B), 0, 1);
        }

        Assert.Equal(2.5, set.Bindings[0].TileSizeMeters);
    }

    [Fact]
    public void TryLoad_FailsForMissingOrBrokenInputs()
    {
        using var fixture = MaterialFixture.Create();
        var errors = new System.Collections.Generic.List<string>();
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.False(GeneratedBuildingTextures.TryLoad(missing, out _, out var error));
        errors.Add(error!);
        File.Delete(Path.Combine(fixture.Root, "materials.json"));
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        fixture.WriteCatalog(3);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        fixture.WriteCatalog();
        fixture.WriteCatalog(duplicateRole: true);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        fixture.WriteCatalog();
        File.Delete(Path.Combine(fixture.Root, "wall_brick.jpg"));
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        File.WriteAllBytes(Path.Combine(fixture.Root, "wall_brick.jpg"), [1, 2, 3]);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        fixture.RecreateImage(0);
        File.Delete(Path.Combine(fixture.Root, "LICENSES.md"));
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        File.WriteAllText(Path.Combine(fixture.Root, "LICENSES.md"), MaterialFixture.LicenseText);
        fixture.WriteCatalog(directoryPart: true);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        fixture.WriteCatalog(missingBasecolor: true);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out error));
        errors.Add(error!);
        Assert.Equal(errors.Count, errors.Distinct().Count());
    }

    [Fact]
    public void TryLoad_FailsWhenCatalogTileSizeDiffersFromMesh()
    {
        using var fixture = MaterialFixture.Create();
        fixture.WriteCatalog(roofClayTileSize: 3.0);
        Assert.False(GeneratedBuildingTextures.TryLoad(fixture.Root, out _, out var error));
        Assert.Equal(
            "materials.json tile_size_meters 3 for role 'roof_clay' differs from the mesh texture tile 1 m that the building texture coordinates are generated with.",
            error);
    }

    [Fact]
    public void Convert_WithBuildingTextures_AttachesTheSetAndWritesVersionTwoMeshes()
    {
        using var materials = MaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = BuildingFeatures();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var result = GeneratedMapPackageConverter.Convert(reader, "textures", package, PreviewPayloadFixture.DefaultTextureMap(), buildingTexturesDirectory: materials.Root);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal(5, result.Model!.Buildings!.Textures!.Files.Count);
        Assert.All(result.Model.Buildings.Textures!.Files.Take(4), file =>
        {
            Assert.Equal(1024, file.Width);
            Assert.Equal(1024, file.Height);
            Assert.Equal(4_194_304, file.Bytes.Length);
        });
        Assert.Equal(8, result.Model.Buildings.Textures.Bindings.Count);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BuildingTexturesApplied);
        Assert.Equal(5, Directory.GetFiles(Path.Combine(package, "buildings", "textures")).Length);
        foreach (var mesh in Directory.GetFiles(Path.Combine(package, "buildings"), "chunk-*.bin"))
        {
            var bytes = File.ReadAllBytes(mesh);
            Assert.Equal(0x314D4250u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
            Assert.Equal((uint)MapPackageBuildingCodec.MeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        }

        Assert.Contains(result.Limitations, limitation => limitation.Contains("base colour only", StringComparison.Ordinal));
    }

    [Fact]
    public void Convert_WithoutBuildingTextures_IsUnchanged()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var result = GeneratedMapPackageConverter.Convert(reader, "textures", package, PreviewPayloadFixture.DefaultTextureMap());
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Null(result.Model!.Buildings!.Textures);
        Assert.False(Directory.Exists(Path.Combine(package, "buildings", "textures")));
        Assert.DoesNotContain(result.Notices, notice => notice.Code.StartsWith("GEO-PKG-037", StringComparison.Ordinal) || notice.Code.StartsWith("GEO-PKG-038", StringComparison.Ordinal));
        var mesh = Directory.GetFiles(Path.Combine(package, "buildings"), "chunk-*.bin").First();
        Assert.Equal((uint)MapPackageBuildingCodec.LegacyMeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(mesh).AsSpan(4)));
    }

    [Fact]
    public void Convert_WithBuildingTexturesAndNoBuildings_Fails()
    {
        using var materials = MaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: []);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var result = GeneratedMapPackageConverter.Convert(reader, "textures", package, PreviewPayloadFixture.DefaultTextureMap(), buildingTexturesDirectory: materials.Root);
        Assert.False(result.Success);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BuildingTexturesInvalid);
        Assert.False(Directory.Exists(package));
    }

    [Fact]
    public void Convert_WithInvalidBuildingTextures_FailsWithoutWriting()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var package = Path.Combine(scratch.Root, "package");
        var result = GeneratedMapPackageConverter.Convert(reader, "textures", package, PreviewPayloadFixture.DefaultTextureMap(), buildingTexturesDirectory: Path.Combine(scratch.Root, "missing"));
        Assert.False(result.Success);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BuildingTexturesInvalid);
        Assert.False(Directory.Exists(package));
    }

    private static List<GeneratedFeature> BuildingFeatures() =>
    [
        Region("gable", Square(100, 100, 160, 160), "residential"),
        Region("flat", Square(300, 100, 360, 160), "industrial"),
    ];

    private static GeneratedFeature Region(string id, GeoPolygon polygon, string usage) =>
        new(GeneratedFeatureKind.Annotation, polygon, "vectors", id, id + "#0", 0,
            new Dictionary<string, string> { ["cleabs"] = "123456", ["hauteur"] = "12", ["usage_1"] = usage });

    private static GeoPolygon Square(double x, double y, double right, double top)
    {
        var points = new[] { (x, y), (right, y), (right, top), (x, top), (x, y) }
            .Select(point => new GeoPosition(new Vector2d(point.Item1, point.Item2))).ToList();
        return new GeoPolygon(new GeoRing(points));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class MaterialFixture : IDisposable
    {
        public const string LicenseText = "Known test licence.\n";
        private static readonly string[] Roles = ["wall_brick", "wall_plaster", "roof_slate", "roof_clay"];
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
        public byte[][] ImageBytes { get; } = new byte[4][];
        public (int Width, int Height)[] SourceDimensions { get; } = new (int, int)[4];
        public Rgba32[] Colours { get; } = [new(110, 70, 40), new(150, 120, 90), new(80, 90, 100), new(130, 80, 55)];

        public static MaterialFixture Create()
        {
            var fixture = new MaterialFixture();
            Directory.CreateDirectory(fixture.Root);
            fixture.WriteCatalog();
            File.WriteAllText(Path.Combine(fixture.Root, "LICENSES.md"), LicenseText);
            for (var index = 0; index < 4; index++)
            {
                fixture.RecreateImage(index);
            }

            return fixture;
        }

        public void RecreateImage(int index)
        {
            var dimensions = index == 0 ? (Width: 64, Height: 32) : (Width: 32, Height: 32);
            SourceDimensions[index] = dimensions;
            using var image = new Image<Rgba32>(dimensions.Width, dimensions.Height, Colours[index]);
            var path = Path.Combine(Root, Roles[index] + ".jpg");
            using (var stream = File.Create(path))
            {
                image.SaveAsJpeg(stream);
            }

            ImageBytes[index] = File.ReadAllBytes(path);
        }

        public void WriteCatalog(int count = 4, bool duplicateRole = false, bool directoryPart = false, bool missingBasecolor = false, double? roofClayTileSize = null)
        {
            var materials = Roles.Take(count).Select((role, index) => new
            {
                asset_id = "Material" + index,
                role,
                maps = missingBasecolor && index == 0 ? (object)new { normal = "normal.jpg" } : new { basecolor = (directoryPart && index == 0 ? "sub/" : "") + role + ".jpg" },
                tile_size_meters = role == "roof_slate" ? 1.5 : role == "roof_clay" ? roofClayTileSize ?? 1.0 : 2.5,
                url = "https://example.invalid/" + role,
            }).ToList();
            if (duplicateRole)
            {
                materials[1] = new { asset_id = "duplicate", role = Roles[0], maps = (object)new { basecolor = Roles[1] + ".jpg" }, tile_size_meters = 2.5, url = "https://example.invalid/duplicate" };
            }

            File.WriteAllText(Path.Combine(Root, "materials.json"), JsonSerializer.Serialize(new { license = "CC0-1.0", materials }));
        }

        public void Dispose() => Directory.Delete(Root, true);
    }
}
