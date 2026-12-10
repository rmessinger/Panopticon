using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Tools.GeoImport;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class BuildingKitCliTests
{
    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithBuildingKit_CarriesKitGeometryAndTextures()
    {
        using var fixture = CycleMapFixture.Create();
        var root = BuildingTexturesCliTests.NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var materials = MakeKitMaterials(Path.Combine(root, "materials"));
            var package = Path.Combine(root, "package");
            var terrainTextures = BuildingTexturesCliTests.MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, output, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package, "--building-textures", materials, "--building-kit"]);
            Assert.True(exit == 0, error);
            Assert.Equal(8, Directory.GetFiles(Path.Combine(package, "buildings", "textures")).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
            var entry = manifest.RootElement.GetProperty("buildings");
            Assert.Equal(8, entry.GetProperty("textures").GetArrayLength());
            Assert.Equal(11, entry.GetProperty("textureBindings").GetArrayLength());
            var bindings = entry.GetProperty("textureBindings");
            Assert.Equal("kit_door.rgba8", TextureOf(bindings, 8));
            Assert.Equal("kit_window.rgba8", TextureOf(bindings, 9));
            Assert.Equal("kit_chimney.rgba8", TextureOf(bindings, 10));
            BuildingTexturesCliTests.AssertMeshes(package, MapPackageBuildingCodec.MeshFormatVersion);
            var variants = DecodedVariants(package);
            Assert.Contains(GeneratedBuildingKitVariants.Door, variants);
            Assert.Contains(GeneratedBuildingKitVariants.Window, variants);
            Assert.Contains(GeneratedBuildingKitVariants.Chimney, variants);
            Assert.Contains("GEO-PKG-040", output);
            Assert.Contains("Placed", output);
            Assert.Empty(error);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithBuildingKitWithoutBuildingTextures_FailsWithoutWriting()
    {
        using var fixture = CycleMapFixture.Create();
        var root = BuildingTexturesCliTests.NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var package = Path.Combine(root, "package");
            var terrainTextures = BuildingTexturesCliTests.MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, _, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package, "--building-kit"]);
            Assert.NotEqual(0, exit);
            Assert.Contains("GEO-PKG-039", error);
            Assert.Contains("--building-textures", error);
            Assert.False(Directory.Exists(package));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithBuildingTexturesOnly_CarriesNoKit()
    {
        using var fixture = CycleMapFixture.Create();
        var root = BuildingTexturesCliTests.NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var materials = MakeKitMaterials(Path.Combine(root, "materials"));
            var package = Path.Combine(root, "package");
            var terrainTextures = BuildingTexturesCliTests.MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, _, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package, "--building-textures", materials]);
            Assert.True(exit == 0, error);
            Assert.Equal(5, Directory.GetFiles(Path.Combine(package, "buildings", "textures")).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
            Assert.Equal(8, manifest.RootElement.GetProperty("buildings").GetProperty("textureBindings").GetArrayLength());
            BuildingTexturesCliTests.AssertMeshes(package, MapPackageBuildingCodec.MeshFormatVersion);
            Assert.DoesNotContain(DecodedVariants(package), variant => variant >= GeneratedBuildingKitVariants.Door);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static class GeneratedBuildingKitVariants
    {
        public const int Door = 8;
        public const int Window = 9;
        public const int Chimney = 10;
    }

    private static string? TextureOf(JsonElement bindings, int variant) =>
        bindings.EnumerateArray()
            .Where(binding => binding.GetProperty("materialVariant").GetInt32() == variant)
            .Select(binding => binding.GetProperty("texture").GetString())
            .FirstOrDefault();

    private static List<int> DecodedVariants(string package)
    {
        var variants = new List<int>();
        foreach (var mesh in Directory.GetFiles(Path.Combine(package, "buildings"), "chunk-*.bin"))
        {
            foreach (var segment in MapPackageBuildingCodec.DecodeMesh(File.ReadAllBytes(mesh), 0, 0).Segments)
            {
                variants.Add(segment.MaterialVariant);
            }
        }

        return variants;
    }

    private static string MakeKitMaterials(string root)
    {
        Directory.CreateDirectory(root);
        var roles = new[] { "wall_brick", "wall_plaster", "roof_slate", "roof_clay" };
        var materials = roles.Select((role, index) =>
        {
            using var image = new Image<Rgba32>(32, 32, new Rgba32((byte)(80 + index * 20), (byte)(90 + index * 15), (byte)(100 + index * 10)));
            using (var stream = File.Create(Path.Combine(root, role + ".jpg")))
            {
                image.SaveAsJpeg(stream);
            }

            var tileSizeMeters = role == "roof_slate" ? 1.5 : role == "roof_clay" ? 1.0 : 2.5;
            return new { asset_id = "Asset" + index, role, maps = new { basecolor = role + ".jpg" }, tile_size_meters = tileSizeMeters, url = "https://example.invalid/" + role };
        }).ToArray();
        WriteKitSheets(root);
        var kit = new
        {
            slug = "kenney-kit",
            name = "Synthetic building kit",
            page_url = "https://example.invalid/kit",
            license = "CC0-1.0",
            zip_sha256 = new string('f', 64),
            sheet_size_px = 32,
            files = new Dictionary<string, string> { ["door"] = "door.png", ["window"] = "window.png", ["chimney"] = "chimney.png" },
            cells_px = new Dictionary<string, int[]> { ["door"] = [4, 2, 16, 30], ["window"] = [18, 10, 30, 22], ["chimney"] = [2, 18, 10, 26] },
        };
        File.WriteAllText(Path.Combine(root, "materials.json"), JsonSerializer.Serialize(new { license = "CC0-1.0", materials, kit }));
        File.WriteAllText(Path.Combine(root, "LICENSES.md"), "Synthetic test licence.\n");
        File.WriteAllText(Path.Combine(root, "KIT-LICENSE.md"), "Synthetic kit licence.\n");
        return root;
    }

    private static void WriteKitSheets(string root)
    {
        var sheets = new (string Name, int[] Cell, Rgba32 Colour)[]
        {
            ("door.png", [4, 2, 16, 30], new Rgba32(210, 20, 30)),
            ("window.png", [18, 10, 30, 22], new Rgba32(20, 210, 30)),
            ("chimney.png", [2, 18, 10, 26], new Rgba32(20, 30, 210)),
        };
        foreach (var (name, cell, colour) in sheets)
        {
            using var image = new Image<Rgba32>(32, 32, new Rgba32(240, 240, 240));
            image.ProcessPixelRows(accessor =>
            {
                for (var y = cell[1]; y < cell[3]; y++)
                {
                    for (var x = cell[0]; x < cell[2]; x++)
                    {
                        accessor.GetRowSpan(y)[x] = colour;
                    }
                }
            });
            image.SaveAsPng(Path.Combine(root, name));
        }
    }

    private static (int Exit, string Output, string Error) RunCli(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }
}
